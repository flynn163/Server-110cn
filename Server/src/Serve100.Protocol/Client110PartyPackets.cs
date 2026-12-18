using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public readonly record struct Client110PartyFatigueRow(byte Slot, ushort FatigueUsed, ushort FatigueLimit);

public readonly record struct Client110LegionPartyRow(byte Slot, ushort FatigueUsed, ushort FatigueLimit,
    ushort WeeklyEntriesUsed, bool FirstExhausted, bool SecondExhausted, bool ThirdExhausted, bool FourthExhausted);

/// <summary>
/// Native 110CN party protocol codecs verified against DNF.exe-0x140000000.mapped.bin:
/// - C12 (3 length variants ending with U32 0xFFFFFFFF sentinel: 22+t / 23+t / 30+t);
/// - N9 FullSync (0x3ff3900): exact +13 + members.Count delta over 100-cap (8B slot config after raw230,
///   U8(0)+U32(0) after raw78, and U8(0) after each member's raw90);
/// - N9 Remove (kind=3): identical 12B layout;
/// - N7 kind=0 ordinary party invitation (0x400c3f2): 19B (U16->U32 before partyId, +2B);
/// - C1396 party search: 76B layout (0x2f3769e).
/// </summary>
public static class Client110PartyPackets
{
    public const int OrdinaryInviteBytes = 19;
    public const int NearbyMenuBytes110 = 11;
    public const int SearchRequestBytes = 76;
    public const int SearchRequest80Bytes = 80;
    public const int SearchRequestShortBytes = 36;
    public const int SlotRoleConfigBytes = 8;
    public const ushort WalkoutNoticeOpcode = 10;
    public const int WalkoutNoticeBytes = 2;

    public const ushort RealtimeInfoCallOpcode = 166;
    public const ushort DisconnInfoNoticeOpcode = 1662;
    public const int DisconnInfoNoticeBytes = 13;
    public const ushort RejoinPartyOpcode = 1646;
    public const int RejoinPartyRequestBytes = 4;
    public const int RejoinPartyRejectedBytes = 7;

    public const ushort ConnectReportOpcode = 2115;
    public const int ConnectReportHeaderBytes = 13;
    public const int ConnectReportBytes = 23;
    public const ushort ConnectDirectReadyNoticeOpcode = 2380;
    public const int ConnectDirectReadyNoticeBytes = 6;
    public const ushort ConnectFinishNoticeOpcode = 2381;
    public const int ConnectFinishNoticeBytes = 17;
    public const int ConnectSlotCapacity = 8;

    public const uint ConnectKindStart = 0;
    public const uint ConnectKindReportPath = 1;
    public const uint ConnectPathLocalBit = 1;
    public const uint ConnectPathPublicBit = 2;
    public const uint ConnectPathRelayBit = 4;

    public const ushort ExpandingPartyUserInfoOpcode = 2147;
    public const int ExpandingPartyUserInfoHeaderBytes = 13;
    public const int ExpandingPartyUserInfoNameBytes = 30;
    public const int ExpandingPartyUserInfoRequestBytes = 52;
    public const int ExpandingPartyUserInfoActionInspect = 0;

    public const ushort ExpandingPartyJoinOrInviteOpcode = 2148;
    public const int ExpandingPartyJoinOrInviteRequestBytes = 53;
    public const int ExpandingPartyJoinOrInviteAckBytes = 7;

    private static readonly byte[] DefaultSlotRoleConfig = new byte[SlotRoleConfigBytes];

    /// <summary>
    /// Parses a 110CN C12 party create/modify payload (any of the three confirmed variants
    /// ending in 0xFFFFFFFF: fixedEnd+4, fixedEnd+5 with options byte, or fixedEnd+12 with 8B slot roles)
    /// into the existing domain <see cref="LocalPartyCreateRequest"/>.
    /// </summary>
    public static LocalPartyCreateRequest ReadCreate110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 15 || body.Length > WireRules.MaximumFrameBytes)
            throw new ProtocolException("110CN Party12 requires a complete bounded native body");

        var reader = new PacketReader(body);
        byte kind = reader.U8();
        byte style = reader.U8();
        byte[] title = style == 0 ? reader.Block(128).ToArray() : [];
        byte capacity = reader.U8();
        uint dungeon = reader.U32();
        byte difficulty = reader.U8();
        ushort detailRaw6 = reader.U16();
        byte detailRaw8 = reader.U8();
        byte semiRaidType = reader.U8();
        ushort semiRaidMode = reader.U16();

        int remaining = reader.Remaining;
        byte options = 0;
        if (remaining == 1)
        {
            // Legacy 100-cap synthetic form (no sentinel)
            options = reader.U8();
        }
        else if (remaining == 4)
        {
            // Variant 3 (0x4a56b56): no options byte, U32(0xFFFFFFFF)
            RequireSentinel(reader.U32());
        }
        else if (remaining == 5)
        {
            // Variant 1 (standard/semi-raid 11 call sites): U8(options) + U32(0xFFFFFFFF)
            options = reader.U8();
            RequireSentinel(reader.U32());
        }
        else if (remaining == 12)
        {
            // Variant 2 (0x53bce38 ordinary party UI & 0x39b8e80 single-member raid N581 auto-confirm):
            // 8B slot role config + U32 trailing field (0xFFFFFFFF sentinel or live non-default filter/channel value such as 17).
            ReadOnlySpan<byte> slotRoles = reader.Raw(SlotRoleConfigBytes);
            _ = reader.U32();
            bool allSeven = true;
            for (int i = 0; i < slotRoles.Length; i++)
            {
                if (slotRoles[i] != 7) { allSeven = false; break; }
            }
            if (allSeven)
                options = 7;
        }
        else
        {
            throw new ProtocolException($"Unsupported 110CN Party12 trailing length: {remaining}");
        }

        reader.End();
        return new LocalPartyCreateRequest(kind, style, title, capacity, dungeon, difficulty,
            detailRaw6, detailRaw8, semiRaidType, semiRaidMode, options);
    }

    public static byte[] Remove110(ushort characterId, byte group = 0, byte channel = 0)
        => LocalPartyPackets.Remove(characterId, group, channel);

    /// <summary>
    /// Native 110CN N10 ENUM_NOTIPACKET_WALKOUT (DNF.exe 0x3ff0a80): fixed 2 bytes [U8 slot, U8 reason].
    /// Displays the leave/kick chat/UI notice for an occupied slot without mutating CPartyInfo or P2P;
    /// must be sent BEFORE N9(kind=2) clears that slot.
    /// </summary>
    public static byte[] Walkout110(byte slot, byte reason = 0)
    {
        if (slot >= ConnectSlotCapacity || reason > 11)
            throw new ProtocolException("Native 110CN N10 walkout requires slot 0..7 and reason 0..11");
        return [slot, reason];
    }

    /// <summary>
    /// Native 110CN N9 kind=2 MemberUpdate (DNF.exe 0x3ff3900: 29 + 14*n bytes before optional legion rows).
    /// Updates member slots and leader in-place while preserving surviving members' stable slots so
    /// CNRDUdpModule::stop() is skipped (wasMyParty==1 &amp;&amp; isMyParty==1), surviving peers skip addPeer(),
    /// and departed slots cleanly detach CDungeonCharacter (0x4962980) and call removePeer(leftSlot) (0x5219560).
    /// </summary>
    public static byte[] MembersUpdate110(
        LocalOculusPartySelfView view,
        IReadOnlyList<LocalPartyMemberView> members,
        byte leaderSlot,
        IReadOnlyList<Client110LegionPartyRow>? legion = null,
        IReadOnlyList<Client110PartyFatigueRow>? fatigues = null)
    {
        int maximum = view is { SemiRaidType: 16, ChannelIndex: 87 } ? 6 : 4;
        if (view is null || view.SemiRaidType > 21 || members is null || members.Count < 1 || members.Count > maximum)
            throw new ProtocolException("Native 110CN N9 kind=2 exceeds its channel party capacity");
        if (view.DetailRaw.Raw3 < 1 || view.DetailRaw.Raw3 > maximum || members.Count > view.DetailRaw.Raw3)
            throw new ProtocolException("Native 110CN N9 kind=2 members exceed the ordinary party capacity");
        var slots = new HashSet<byte>();
        var ids = new HashSet<ushort>();
        foreach (var member in members)
        {
            if (member.Uid == 0 || member.Slot >= view.DetailRaw.Raw3 || !slots.Add(member.Slot) || !ids.Add(member.Uid))
                throw new ProtocolException("Native 110CN N9 kind=2 requires unique nonzero identities and unique occupied slots within capacity");
        }
        if (!slots.Contains(leaderSlot))
            throw new ProtocolException("Native 110CN N9 kind=2 leader must occupy a member slot");

        var header = view.HeaderRaw;
        var post = view.PostRaw;
        var writer = new PacketWriter(29 + 14 * members.Count + FatigueBudget(fatigues) + LegionBudget(legion))
            .U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex)
            .U8(view.ChannelGroup).U8(view.ChannelIndex).U8(header.Raw2).U8(2).U8(header.Raw4).U8(header.Raw5)
            .U8((byte)members.Count);

        foreach (var entry in members)
        {
            var member = entry.Raw;
            writer.U8(entry.Slot).U16(entry.Uid).U8(member.RawC5).U8(member.RawBySlotB8)
                .U8(member.RawByOrdinalC0).U8(member.RawA7).U8(member.RawBySlotA0).U8(member.Raw90)
                .U8(0) // +1B @ 0x3ff4806
                .U32(member.RawU32);
        }

        writer.U8(0).U8(post.Raw5A).U8(leaderSlot).U8(post.ResetDungeonFlag).U8(post.Raw64)
            .U8(post.Raw6D).U8(post.Raw6E).U8(post.Raw77).U8(view.SemiRaidType).U8(post.Raw239).U8(post.Raw78);
        WriteFatigueTail(writer, members, fatigues);
        return WriteLegionTail(writer, view.ChannelIndex, members, legion);
    }

    public static byte[] Self110(ushort characterId, byte group = 0, byte channel = 0)
    {
        if (characterId == 0)
            throw new ProtocolException("Native 110CN self party requires a current character");
        return Self110(new LocalOculusPartySelfView(9999, characterId, group, channel, 0, characterId, 0, 0, 0, 0, 0,
            new(0, 0, 0), new(0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new(0, 0, 0, 0, 0, 0, 0), new(0, 0, 0, 0, 0, 0, 0, 0, 0)));
    }

    public static byte[] Self110(LocalOculusPartySelfView view, IReadOnlyList<Client110PartyFatigueRow>? fatigues = null)
    {
        if (view is null || view.SelfSlot != 0 || view.SemiRaidType > 21)
            throw new ProtocolException("Native 110CN N9 requires one known slot0 member and a supported party type");
        return Write110(view, [new(view.SelfSlot, view.SelfUid, view.MemberRaw)], view.PostRaw.Raw50, default, fatigues: fatigues);
    }

    public static byte[] Self110(LocalOculusPartySelfView view, ReadOnlySpan<byte> titleBytes)
    {
        if (view is null || titleBytes.Contains((byte)0))
            throw new ProtocolException("Native 110CN N9 requires original non-NUL title bytes");
        return Self110(view with { TitleBytes = titleBytes.ToArray() });
    }

    public static byte[] Members110(
        LocalOculusPartySelfView view,
        IReadOnlyList<LocalPartyMemberView> members,
        byte leaderSlot,
        ReadOnlySpan<byte> slotRoles8 = default,
        IReadOnlyList<Client110LegionPartyRow>? legion = null,
        IReadOnlyList<Client110PartyFatigueRow>? fatigues = null)
    {
        int maximum = view is {SemiRaidType:16,ChannelIndex:87} ? 6 : 4;
        if (view is null || view.SemiRaidType > 21 || members is null || members.Count < 1 || members.Count > maximum)
            throw new ProtocolException("Native 110CN N9 exceeds its channel party capacity");
        if (view.DetailRaw.Raw3 < 1 || view.DetailRaw.Raw3 > maximum || members.Count > view.DetailRaw.Raw3)
            throw new ProtocolException("Native 110CN N9 members exceed the ordinary party capacity");
        var slots = new HashSet<byte>();
        var ids = new HashSet<ushort>();
        foreach (var member in members)
        {
            if (member.Uid == 0 || member.Slot >= view.DetailRaw.Raw3 || !slots.Add(member.Slot) || !ids.Add(member.Uid))
                throw new ProtocolException("Native 110CN N9 requires unique nonzero identities and unique occupied slots within capacity");
        }
        if (!slots.Contains(leaderSlot))
            throw new ProtocolException("Native 110CN N9 leader must occupy a member slot");
        return Write110(view, members, leaderSlot, slotRoles8, legion, fatigues);
    }

    private static byte[] Write110(
        LocalOculusPartySelfView view,
        IReadOnlyList<LocalPartyMemberView> members,
        byte leaderSlot,
        ReadOnlySpan<byte> slotRoles8,
        IReadOnlyList<Client110LegionPartyRow>? legion = null,
        IReadOnlyList<Client110PartyFatigueRow>? fatigues = null)
    {
        if (view.TitleBytes.Length > 63 || (view.TitleStyleRaw != 0 && !view.TitleBytes.IsEmpty))
            throw new ProtocolException("Native 110CN N9 custom title requires fewer than 64 encoded bytes and preset0");
        if (!slotRoles8.IsEmpty && slotRoles8.Length != SlotRoleConfigBytes)
            throw new ProtocolException("Native 110CN N9 slot role config must be exactly 8 bytes");

        var header = view.HeaderRaw;
        var detail = view.DetailRaw;
        var post = view.PostRaw;
        ReadOnlySpan<byte> roles = slotRoles8.IsEmpty ? DefaultSlotRoleConfig : slotRoles8;

        // 110CN N9 FullSync (0x3ff3900): +13B header (8B after raw230, 5B after raw78) + 1B per member (after raw90)
        var writer = new PacketWriter(88 + view.TitleBytes.Length + 14 * (members.Count - 1) + FatigueBudget(fatigues) + LegionBudget(legion))
            .U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex)
            .U8(view.ChannelGroup).U8(view.ChannelIndex).U8(header.Raw2).U8(0).U8(header.Raw4).U8(header.Raw5)
            .U8(detail.Raw0).U8(view.TitleStyleRaw);
        if (view.TitleStyleRaw == 0)
            writer.Block(view.TitleBytes.Span);
        writer.U8(detail.Raw5A).U8(detail.Raw3)
            .U32(view.DungeonIndex).U8(view.Difficulty).U16(detail.Raw6).U8(detail.Raw8)
            .U8(view.SemiRaidType).U16(view.SemiRaidMode).U8(detail.Raw64).U8(detail.Raw6D)
            .U8(detail.Raw6E).U8(detail.Raw77).U32(detail.Raw7C).U8(detail.Raw228).U8(detail.Raw22C)
            .U8(detail.Raw230)
            .Raw(roles) // +8B @ 0x3ff3e10..0x3ff3e3a
            .U8(detail.Raw239).U8(detail.Raw78)
            .U8(0).U32(0) // +5B @ 0x3ff3e78..0x3ff3e84
            .U8((byte)members.Count);

        foreach (var entry in members)
        {
            var member = entry.Raw;
            writer.U8(entry.Slot).U16(entry.Uid).U8(member.RawC5).U8(member.RawBySlotB8)
                .U8(member.RawByOrdinalC0).U8(member.RawA7).U8(member.RawBySlotA0).U8(member.Raw90)
                .U8(0) // +1B @ 0x3ff4806
                .U32(member.RawU32);
        }

        writer.U8(0).U8(post.Raw5A).U8(leaderSlot).U8(post.ResetDungeonFlag).U8(post.Raw64)
            .U8(post.Raw6D).U8(post.Raw6E).U8(post.Raw77).U8(view.SemiRaidType).U8(post.Raw239).U8(post.Raw78);
        WriteFatigueTail(writer, members, fatigues);
        return WriteLegionTail(writer, view.ChannelIndex, members, legion);
    }

    private static int FatigueBudget(IReadOnlyList<Client110PartyFatigueRow>? rows) => rows is null ? 0 : rows.Count * 4;

    // N9 0x3ff5192..0x3ff5261: writes U32(count) + count * (U16 fatigueUsed + U16 fatigueLimit)
    // mapped in ascending slot order to CUser+0xd60/+0xd64 via 0x4a4cfe0(member, limit - used, limit).
    private static void WriteFatigueTail(PacketWriter writer, IReadOnlyList<LocalPartyMemberView> members,
        IReadOnlyList<Client110PartyFatigueRow>? rows)
    {
        if (rows is null)
        {
            writer.U32(0);
            return;
        }
        if (rows.Count != members.Count || !rows.Select(row => row.Slot).SequenceEqual(members.Select(m => m.Slot).Order()))
            throw new ProtocolException("Party fatigue rows must match occupied slots in ascending order");
        writer.U32((uint)rows.Count);
        foreach (var row in rows)
            writer.U16(row.FatigueUsed).U16(row.FatigueLimit);
    }

    private static int LegionBudget(IReadOnlyList<Client110LegionPartyRow>? rows) => rows is null ? 0 : 5 + 14 * 4;

    // N9 0x3ff526f -> 0x184bb90. The selector is distinct from the party's SemiRaidType.
    // 0x11c1f30 assigns rows to occupied slots in ascending order without reading a uid.
    private static byte[] WriteLegionTail(PacketWriter writer, byte channel, IReadOnlyList<LocalPartyMemberView> members,
        IReadOnlyList<Client110LegionPartyRow>? rows)
    {
        if (rows is null) return writer.U8(0).Bytes();
        byte selector = channel switch
        {
            81 => 23, 84 => 28, 91 => 36,
            _ => throw new ProtocolException("Unexpected legion party channel")
        };
        if (rows.Count != members.Count || !rows.Select(row => row.Slot).SequenceEqual(members.Select(m => m.Slot).Order()))
            throw new ProtocolException("Legion party rows must match occupied slots in ascending order");
        byte phases = channel == 81 ? (byte)4 : (byte)3;
        writer.U8(selector).U32((uint)rows.Count).U8(phases);
        foreach (var row in rows)
        {
            writer.U16(row.FatigueUsed).U16(row.FatigueLimit).U16(row.WeeklyEntriesUsed)
                .U16(Convert.ToUInt16(row.FirstExhausted)).U16(Convert.ToUInt16(row.SecondExhausted))
                .U16(Convert.ToUInt16(row.ThirdExhausted));
            if (phases == 4) writer.U16(Convert.ToUInt16(row.FourthExhausted));
        }
        return writer.Bytes();
    }

    /// <summary>
    /// Native 110CN C10 party invite/peer request (0x144a5be90 writes 15B: U16 target + U8 kind + 3xU32;
    /// also accepts 13B legacy ordinary/nearby-menu and 7B prefix forms).
    /// </summary>
    public static LocalPartyInviteRequest ReadInvite110(ReadOnlySpan<byte> body)
    {
        if (body.Length is 7 or 13)
            return LocalPartyPeerPackets.ReadInvite(body);
        if (body.Length != 15)
            throw new ProtocolException("110CN party invite requires a 7-, 13-, or 15-byte peer body");
        var reader = new PacketReader(body);
        ushort target = reader.U16();
        byte kind = reader.U8();
        uint peer = reader.U32();
        uint raw7 = reader.U32();
        uint raw11 = reader.U32();
        reader.End();
        return new LocalPartyInviteRequest(target, kind, peer, unchecked((ushort)raw7), raw11);
    }

    /// <summary>
    /// Native 110CN N7 kind=0 ordinary party invitation (0x400c2a0..0x400c3fc):
    /// 19 bytes total (the 100-cap U16(0) before partyId expanded to U32(0) at 0x400c3f2).
    /// </summary>
    public static byte[] Invite110(ushort inviter, uint peer, uint partyId, ushort conditionRaw = 0)
        => new PacketWriter(OrdinaryInviteBytes)
            .U16(inviter).U8(0).U32(peer).U16(0).U16(conditionRaw).U32(0).U32(partyId).Bytes();

    /// <summary>
    /// Native 110CN N7 kind=15 nearby player menu response (0x14400c66e..0x14400c6f3):
    /// 11 bytes total — appends U16(viewerUid) after U16(partyId ?? 0xFFFF), which the client
    /// compares against g_MyCharUid (0x14b002570) before opening ShowPlayerMenu (0x1455f2c10).
    /// </summary>
    public static byte[] NearbyMenu110(ushort target, ushort? partyId, ushort viewerUid)
    {
        if (target == 0 || viewerUid == 0)
            throw new ProtocolException("110CN nearby menu N7 requires nonzero target and viewer UIDs");
        return new PacketWriter(NearbyMenuBytes110)
            .U16(target)
            .U8(LocalPartyPeerPackets.NearbyMenuKind)
            .U32(0)
            .U16(partyId ?? ushort.MaxValue)
            .U16(viewerUid)
            .Bytes();
    }

    /// <summary>
    /// Native 110CN C1396 party search request:
    /// - 80B full layout (0x142f3769e / 0x142fb53c4): U16 + U8 + 7*U32 + U16 + U16 + U8 + 44B tail
    /// - 36B short layout (0x144a5d19d): U16 + U8 + 7*U32 + U16 + U16 + U8
    /// - Also accepts legacy 76B and 62B 100-cap layouts.
    /// </summary>
    public static LocalPartySearchRequest ReadSearch110(ReadOnlySpan<byte> body)
    {
        if (body.Length == 62)
            return LocalPartySearchPackets.Read(body);
        if (body.Length is SearchRequestShortBytes or SearchRequest80Bytes)
        {
            var r = new PacketReader(body);
            ushort requester = r.U16();
            byte kind = r.U8();
            uint raw0 = r.U32();
            uint raw1 = r.U32();
            int raw2 = r.I32();
            _ = r.I32(); // filter1 (-1)
            _ = r.I32(); // filter2 (-1)
            _ = r.I32(); // filter3 (-1)
            _ = r.U32(); // filter4 (0)
            ushort channelOrPage = r.U16();
            ushort character = r.U16();
            byte flags = r.U8();
            byte[] title = [];
            if (body.Length == SearchRequest80Bytes)
            {
                ReadOnlySpan<byte> tail44 = body[36..];
                int nul44 = tail44.IndexOf((byte)0);
                int len44 = nul44 < 0 ? Math.Min(32, tail44.Length) : Math.Min(32, nul44);
                title = tail44[..len44].ToArray();
            }
            return new LocalPartySearchRequest(
                requester, kind, raw0, raw1, raw2,
                Group: 0, Channel: channelOrPage, Character: character, JobRaw: flags, Page: 0,
                Sort: 0, Direction: 0, MyChannel: 0, ReadyOnly: 0, SemiRaidType: 0, Roles: 0, TitleBytes: title);
        }
        if (body.Length != SearchRequestBytes)
            throw new ProtocolException("110CN party search C1396 requires 76 bytes");

        var reader = new PacketReader(body);
        var request = new LocalPartySearchRequest(
            reader.U16(), reader.U8(), reader.U32(), reader.U32(), reader.I32(),
            reader.U16(), reader.U16(), reader.U16(), reader.U8(), reader.U16(),
            reader.U8(), reader.U8(), reader.U8(), reader.U8(), reader.U8(), reader.U8(), []);

        // 110CN appends extended filter/title buffer (46B remaining); extract up to first NUL within 32B title slice.
        ReadOnlySpan<byte> tail = body[30..];
        int nul = tail.IndexOf((byte)0);
        int titleLen = nul < 0 ? Math.Min(32, tail.Length) : Math.Min(32, nul);
        return request with { TitleBytes = tail[..titleLen].ToArray() };
    }

    /// <summary>
    /// Native 110CN C2115 (0x0843) party connection arbitration report (0x14521bbc4 / 0x14521bd0f / 0x1451fdc66):
    /// 23 bytes total — 13B embedded struct header followed by U32(kind), U16(slot), U32(pathBit).
    /// </summary>
    public static Client110PartyConnectReport ReadConnectReport110(ReadOnlySpan<byte> body)
    {
        if (body.Length != ConnectReportBytes)
            throw new ProtocolException($"110CN party connect report C2115 requires {ConnectReportBytes} bytes");
        uint kind = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(ConnectReportHeaderBytes, 4));
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(ConnectReportHeaderBytes + 4, 2));
        uint pathBit = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(ConnectReportHeaderBytes + 6, 4));
        return new Client110PartyConnectReport(kind, slot, pathBit);
    }

    /// <summary>
    /// Native 110CN N2380 (0x094c, 0x143fe2510): 6 bytes [U16 peerSlot, U8 directMask, 0, 0, 0].
    /// Confirms bidirectional local/public direct probe reachability so the client stops re-probing.
    /// </summary>
    public static byte[] ConnectDirectReadyNotice110(ushort peerSlot, byte directMask)
    {
        if (peerSlot >= ConnectSlotCapacity)
            throw new ProtocolException("110CN N2380 peer slot must be within 0..7");
        byte[] body = new byte[ConnectDirectReadyNoticeBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, peerSlot);
        body[2] = (byte)(directMask & 0x03);
        return body;
    }

    /// <summary>
    /// Native 110CN N2381 (0x094d, 0x143fe2440): 17 bytes [U8 relayMask] + 8 * [U8 directMask, U8 finishedFlag].
    /// Finalizes per-slot direct vs TCP relay routing and transitions peers to UDP_STATE_CONNECT (0).
    /// </summary>
    public static byte[] ConnectFinishNotice110(byte relayMask, ReadOnlySpan<Client110PartyConnectSlotDecision> slots)
    {
        if (slots.Length > ConnectSlotCapacity)
            throw new ProtocolException("110CN N2381 supports at most 8 slot decisions");
        byte[] body = new byte[ConnectFinishNoticeBytes];
        body[0] = relayMask;
        for (int i = 0; i < slots.Length; i++)
        {
            body[1 + i * 2] = (byte)(slots[i].DirectMask & 0x03);
            body[2 + i * 2] = slots[i].FinishedFlag != 0 ? (byte)1 : (byte)0;
        }
        return body;
    }

    /// <summary>
    /// Native 110CN N1662 ENUM_NOTIPACKET_PARTY_DISCONN_INFO (DNF.exe 0x3fe26b0):
    /// fixed 13 bytes [U32 partyKey, U8 channelGroup, U16 channelIndex, U16 reserved(0), U32 modeFlag].
    /// Same-channel modeFlag==1 opens popup 0x692 confirming C1646; modeFlag!=1 sends C1646 directly.
    /// </summary>
    public static byte[] DisconnInfo110(uint partyKey, byte channelGroup, ushort channelIndex, uint modeFlag = 1)
        => new PacketWriter(DisconnInfoNoticeBytes)
            .U32(partyKey)
            .U8(channelGroup)
            .U16(channelIndex)
            .U16(0)
            .U32(modeFlag)
            .Bytes();

    /// <summary>
    /// Native 110CN C1646 ENUM_CMDPACKET_REJOIN_PARTY (DNF.exe 0x3fe27ae / 0x3ffac00 / 0x1840140):
    /// fixed 4 bytes [U32 partyKey] (slot 8 LittleEndianXtea 8B block trimmed to 4B).
    /// </summary>
    public static uint ReadRejoinParty110(ReadOnlySpan<byte> body)
    {
        if (body.Length != RejoinPartyRequestBytes)
            throw new ProtocolException($"110CN rejoin party C1646 requires {RejoinPartyRequestBytes} bytes");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    /// <summary>
    /// Native 110CN ACK1646 success (DNF.exe 0x3f5e9c0): strictly 1 byte [0x01].
    /// </summary>
    public static byte[] RejoinPartyAccepted110() => [1];

    /// <summary>
    /// Native 110CN ACK1646 failure (DNF.exe 0x3f5ea08): strictly 7 bytes [U8(0), U16(errorCode), U32(partyKey)].
    /// Every error branch unconditionally reads U32 partyKey after U16 errorCode.
    /// </summary>
    public static byte[] RejoinPartyRejected110(ushort errorCode, uint partyKey)
        => new PacketWriter(RejoinPartyRejectedBytes)
            .U8(0)
            .U16(errorCode)
            .U32(partyKey)
            .Bytes();

    /// <summary>
    /// Native 110CN C2147 ENUM_CMDPACKET_EXPANDING_PARTY_MATCHING_USER_INFO (DNF.exe 0x55f4d97..0x55f50df):
    /// 52B logical body (13B embedded header + I32 actionType + I32 lookupMode + U8 serverGroup + 30B CP936 targetName).
    /// Also accepts 56B 8-byte cipher padded tail for callers before codec trimming.
    /// </summary>
    public static Client110ExpandingPartyUserInfoRequest ReadExpandingPartyUserInfo110(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (ExpandingPartyUserInfoRequestBytes or 56))
            throw new ProtocolException($"110CN C2147 requires {ExpandingPartyUserInfoRequestBytes} bytes");
        var reader = new PacketReader(body[..ExpandingPartyUserInfoRequestBytes]);
        _ = reader.Raw(ExpandingPartyUserInfoHeaderBytes);
        int actionType = reader.I32();
        int lookupMode = reader.I32();
        byte serverGroup = reader.U8();
        string targetName = DecodeFixedName54936(reader.Raw(ExpandingPartyUserInfoNameBytes));
        reader.End();
        return new Client110ExpandingPartyUserInfoRequest(actionType, lookupMode, serverGroup, targetName);
    }

    /// <summary>
    /// Native 110CN ACK2147 Inspect success (DNF.exe 0x3f805d0 -> 0x3f80c34 -> 0x4302850):
    /// [U8(1), U32(0), U32(targetCharUid)] + Mode0[3..] + Mode3[3..].
    /// </summary>
    public static byte[] ExpandingPartyUserInfoInspectAck110(uint targetCharUid, ReadOnlySpan<byte> mode0Packet, ReadOnlySpan<byte> mode3Packet)
    {
        if (mode0Packet.Length <= 3 || mode0Packet[0] != 0 || mode3Packet.Length <= 3 || mode3Packet[0] != 3)
            throw new ProtocolException("110CN ACK2147 inspect payload requires complete Mode0 and Mode3 actor frames");
        ReadOnlySpan<byte> mode0Body = mode0Packet[3..];
        ReadOnlySpan<byte> mode3Body = mode3Packet[3..];
        return new PacketWriter(9 + mode0Body.Length + mode3Body.Length)
            .U8(1)
            .U32(0)
            .U32(targetCharUid)
            .Raw(mode0Body)
            .Raw(mode3Body)
            .Bytes();
    }

    /// <summary>
    /// Native 110CN ACK2147 failure (DNF.exe 0x3f80570): 3 bytes [U8(0), U16(errorCode)].
    /// </summary>
    public static byte[] ExpandingPartyUserInfoRejectedAck110(ushort errorCode = 0)
        => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    /// <summary>
    /// Native 110CN C2148 ENUM_CMDPACKET_EXPANDING_PARTY_MATCHING_JOIN_OR_INVITE (DNF.exe 0x55f50f0..0x55f5405):
    /// 53B logical body (13B embedded header + I32 lookupMode + I32 reserved + U8 serverGroup + 30B CP936 targetName + U8 flag).
    /// Also accepts 56B 8-byte cipher padded tail for callers before codec trimming.
    /// </summary>
    public static Client110ExpandingPartyJoinOrInviteRequest ReadExpandingPartyJoinOrInvite110(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (ExpandingPartyJoinOrInviteRequestBytes or 56))
            throw new ProtocolException($"110CN C2148 requires {ExpandingPartyJoinOrInviteRequestBytes} bytes");
        var reader = new PacketReader(body[..ExpandingPartyJoinOrInviteRequestBytes]);
        _ = reader.Raw(ExpandingPartyUserInfoHeaderBytes);
        int lookupMode = reader.I32();
        int reserved = reader.I32();
        byte serverGroup = reader.U8();
        string targetName = DecodeFixedName54936(reader.Raw(ExpandingPartyUserInfoNameBytes));
        byte flag = reader.U8();
        reader.End();
        return new Client110ExpandingPartyJoinOrInviteRequest(lookupMode, reserved, serverGroup, targetName, flag);
    }

    /// <summary>
    /// Native 110CN ACK2148 success (DNF.exe 0x3f80140): strictly 7 bytes [U8(1), U32(resultType: 0=invite/1=apply), U8(channelGroup), U8(channelNo)].
    /// </summary>
    public static byte[] ExpandingPartyJoinOrInviteAcceptedAck110(uint resultType, byte channelGroup, byte channelNo)
        => new PacketWriter(ExpandingPartyJoinOrInviteAckBytes)
            .U8(1)
            .U32(resultType)
            .U8(channelGroup)
            .U8(channelNo)
            .Bytes();

    /// <summary>
    /// Native 110CN ACK2148 failure (DNF.exe 0x3f80375..0x3f8039b): strictly 7 bytes [U8(0), U16(errorCode), U8(channelGroup), U8(channelNo), U16(partyId)].
    /// </summary>
    public static byte[] ExpandingPartyJoinOrInviteRejectedAck110(ushort errorCode, byte channelGroup = 0, byte channelNo = 0, ushort partyId = 0)
        => new PacketWriter(ExpandingPartyJoinOrInviteAckBytes)
            .U8(0)
            .U16(errorCode)
            .U8(channelGroup)
            .U8(channelNo)
            .U16(partyId)
            .Bytes();

    private static string DecodeFixedName54936(ReadOnlySpan<byte> raw)
    {
        int zeroIndex = raw.IndexOf((byte)0);
        ReadOnlySpan<byte> trimmed = zeroIndex >= 0 ? raw[..zeroIndex] : raw;
        if (trimmed.IsEmpty)
            return string.Empty;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(54936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
        return encoding.GetString(trimmed).TrimEnd('\0');
    }

    private static void RequireSentinel(uint sentinel)
    {
        if (sentinel != 0xFFFF_FFFFu)
            throw new ProtocolException($"110CN Party12 trailing sentinel mismatch: 0x{sentinel:X8}");
    }
}

public readonly record struct Client110PartyConnectReport(uint Kind, ushort Slot, uint PathBit);

public readonly record struct Client110PartyConnectSlotDecision(byte DirectMask, byte FinishedFlag);

public readonly record struct Client110ExpandingPartyUserInfoRequest(int ActionType, int LookupMode, byte ServerGroup, string TargetName);

public readonly record struct Client110ExpandingPartyJoinOrInviteRequest(int LookupMode, int Reserved, byte ServerGroup, string TargetName, byte Flag);
