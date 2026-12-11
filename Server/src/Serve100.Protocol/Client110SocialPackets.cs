using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

/// <summary>
/// Decoded 110CN C416 linked chat request (native producer 0x4b2ef0b..0x4b2f223).
/// Unlike 100-cap, 110CN writes the 240-byte item-link array BEFORE the message text DSTR.
/// </summary>
public sealed record Client110LinkedChatRequest(
    byte Kind,
    ushort Target,
    uint Slot,
    IReadOnlyList<byte[]> Links,
    string Text,
    string? TargetName = null,
    byte? Server = null)
{
    public byte[] PackLinksBlob() => Client110SocialPackets.PackItemLinks(Links);

    public LocalChatRequest ToLocalChatRequest()
        => new(Kind, Target, Slot, Text, TargetName, Server, PackLinksBlob());
}

/// <summary>
/// Decoded 110CN C368 quick-chat save request (native producer 0x428a944).
/// Appends a 1-byte account-wide flag (0 or 1) after the 300-byte slot block, totaling 306 bytes.
/// </summary>
public sealed record Client110QuickChatSaveRequest(byte Block, ImmutableArray<byte> Data, bool AccountWide)
{
    public LocalQuickChatSaveDto ToLocalDto() => new(Block, Data);
}

/// <summary>
/// Native 110CN social, chat, item-link, pet satiety, and visibility helper wire layouts verified
/// against unpacked 110CN DNF.exe (ImageBase 0x140000000).
/// Only layouts that differ from 100-cap or provide 110CN multi-actor/shell helpers live here;
/// identical packets (N6, N22, N65, N105, N118, N488 mode 0, C35, C623, ACK17/416) reuse 100-cap codecs.
/// </summary>
public static class Client110SocialPackets
{
    // C1709 native sender 0x24ab360 writes a single byte; Cast5 slot 1 uses an eight-byte block.
    public const ushort CommunityStatusOpcode=1709,CommunityStatusNoticeOpcode=1742;
    private static readonly Encoding CommunityNameEncoding=CreateEncoding(936);

    public static bool TryReadCommunityStatus(ReadOnlySpan<byte> body,out byte value)
    {
        value=body.Length==0?(byte)0:body[0];
        return body.Length==1||body.Length==8&&body[1..].IndexOfAnyExcept((byte)0)<0;
    }

    // N1742 consumer 0x3fff1a0 reads one packed 0x20-byte row.
    public static byte[] CommunityStatusNotice(byte server,string name,byte value)
    {
        var row=new byte[32];
        try
        {
            int bytes=CommunityNameEncoding.GetByteCount(name);
            if(server==0||bytes is <1 or >29||name.Contains('\0'))
                throw new ProtocolException("Invalid 110CN community identity");
            CommunityNameEncoding.GetBytes(name,row.AsSpan(1,30));
        }
        catch(EncoderFallbackException){throw new ProtocolException("Invalid 110CN community name encoding");}
        row[0]=server;
        row[31]=value;
        return row;
    }

    public const ushort ChatNoticeOpcode = LocalChatPackets.AreaOpcode;               // N12 (0x4008bb0)
    public const ushort ChatOpcode = LocalChatPackets.Opcode;                         // C17 (0x4b2ef0b)
    public const ushort LinkedChatOpcode = LocalChatPackets.LinkedOpcode;             // C416 (0x4b2ef0b..0x4b2f223)
    public const ushort LinkedAreaChatNoticeOpcode = 356;                             // N356 (0x4b09b80)
    public const ushort LinkedPrivateChatNoticeOpcode = 357;                          // N357 (0x4b09f90)
    public const ushort LinkedMegaphoneOpcode = LocalChatPackets.LinkedMegaphoneOpcode; // N358 (0x4b09530)
    public const ushort PetSatietyOpcode = 103;                                       // N103 (0x3fb2400)
    public const ushort MotionNoticeOpcode = 546;                                     // N546 (0x400f9c0 ENUM_NOTIPACKET_USER_STATE_MOTION)
    public const ushort QuickChatSaveOpcode = LocalQuickChatPackets.SaveOpcode;       // C368 (0x428a944)
    public const int MotionNoticeBytes = 15;                                          // U16(actorId)+13B C623 body (0x400f9c0..0x400fa47)

    public const int ItemLinkBytes = 240;                                             // 0xF0 (0x4b2f1ed / 0x4b07971)
    public const int LegacyItemLinkBytes = LocalChatPackets.ItemLinkBytes;            // 206
    public const int PetSatietyNoticeBytes = 10;                                      // U32 + U32 + U16 (0x3fb2400)
    public const int LegacyPetSatietyNoticeBytes = 8;                                 // U32 + U32 (100-cap)
    public const int QuickChatSaveBytes = 306;                                        // U8 + U32(300) + Raw(300) + U8 (0x428a944)
    public const int TownActorEntryBytes = 9;                                         // U16*3 + U8*3 (0x3ffd5fb..0x3ffd65b)

    public const byte Mode3SubMode = 3;
    public const int Mode3HeaderBytes = 67;                                           // 0x43 (0x4308098 ReadRaw)
    public const int Mode3OuterPrefixBytes = 5;                                       // U8(3) + U16(count) + U8(group) + U8(ch)
    public const int Mode3MinimumPrefixBytes = Mode3OuterPrefixBytes + Mode3HeaderBytes + 2 + 8 + 4 + LocalEntryPackets.StatsBytes + 1;

    public const byte MaxChatKindExclusive = 0x53;                                    // 83 (0x4008be6 / 0x4b0959c)
    public const byte MaxChatFlagExclusive = 0xFA;                                    // 250 (0x4008c1b)
    public const int MaxCharacterJob = 16;                                            // Includes 110CN Archer (job 16)

    private static readonly Encoding TextEncoding = CreateEncoding();

    private static Encoding CreateEncoding(int codePage=54936)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // Native N12 (0x4008bb0..0x4008cab):
    // U8(kind < 0x53) + U16(actorId) + U8(flag < 0xFA) + DSTR(message, max=256) + DSTR(guildLabel, max=17) + U32(extraTail).
    // Consumer resolves speaker name from scene actor table via actorId (0x4008ce9 -> 0x144a533d0);
    // there is no sender DSTR or color U32 on the wire.
    public static byte[] ChatNoticeFrom100(ReadOnlySpan<byte> legacyN12Body, uint extraTail = 0)
    {
        var reader = new PacketReader(legacyN12Body);
        byte kind = reader.U8();
        if (kind >= MaxChatKindExclusive)
            throw new ProtocolException("110CN N12 chat kind exceeds consumer limit");
        _ = reader.U16();
        byte flag = reader.U8();
        if (flag >= MaxChatFlagExclusive)
            throw new ProtocolException("110CN N12 chat flag exceeds consumer limit");
        string message = Decode(reader.Block(1024));
        if (message.Length >= 256)
            throw new ProtocolException("110CN N12 message exceeds consumer capacity");
        string guildLabel = Decode(reader.Block(68));
        if (guildLabel.Length >= 17)
            throw new ProtocolException("110CN N12 guild label exceeds consumer capacity");
        reader.End();

        return new PacketWriter(legacyN12Body.Length + 4)
            .Raw(legacyN12Body)
            .U32(extraTail)
            .Bytes();
    }

    public static byte[] ChatNotice(byte kind, ushort actorId, string message, string guildLabel = "", byte flag = 1, uint extraTail = 0)
    {
        if (kind >= MaxChatKindExclusive)
            throw new ProtocolException("110CN N12 chat kind exceeds consumer limit");
        if (flag >= MaxChatFlagExclusive)
            throw new ProtocolException("110CN N12 chat flag exceeds consumer limit");

        var writer = new PacketWriter(2048).U8(kind).U16(actorId).U8(flag);
        WriteText(writer, message, 256);
        WriteText(writer, guildLabel, 17);
        return writer.U32(extraTail).Bytes();
    }

    // Native C17 (0x4b2ef0b..0x4b2f143, cipher slot 3, block size 16):
    // U8(kind) + U16(target) + U32(slot) + DSTR(text, max 4096) + [NamesTarget ? DSTR(targetName, max 124) + U8(server)].
    public static int? TryChatLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7) return null;
        byte kind = body[0];
        int pos = 7;
        if (!TrySkipBlock(body, ref pos, 4096)) return null;
        if (LocalChatPackets.NamesTarget(kind))
        {
            if (!TrySkipBlock(body, ref pos, 124)) return null;
            if (pos + 1 > body.Length) return null;
            pos += 1;
        }
        return pos;
    }

    // Native C416 (0x4b2ef0b..0x4b2f223, cipher slot 10, block size 4):
    // U8(kind) + U16(target) + U32(slot) + [NamesTarget ? DSTR(targetName, max 124) + U8(server)]
    // + U8(linkCount >= 1) + linkCount * Raw(240) + DSTR(text, max 4096).
    public static int? TryLinkedChatLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7) return null;
        byte kind = body[0];
        int pos = 7;
        if (LocalChatPackets.NamesTarget(kind))
        {
            if (!TrySkipBlock(body, ref pos, 124)) return null;
            if (pos + 1 > body.Length) return null;
            pos += 1;
        }
        if (pos + 1 > body.Length) return null;
        byte count = body[pos++];
        if (count == 0) return null;
        int linkBytes = count * ItemLinkBytes;
        if (linkBytes > body.Length - pos) return null;
        pos += linkBytes;
        if (!TrySkipBlock(body, ref pos, 4096)) return null;
        return pos;
    }

    public static Client110LinkedChatRequest ReadLinkedChatRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte kind = reader.U8();
        ushort target = reader.U16();
        uint slot = reader.U32();
        string? targetName = null;
        byte? server = null;
        if (LocalChatPackets.NamesTarget(kind))
        {
            targetName = Decode(reader.Block(124));
            server = reader.U8();
        }

        byte count = reader.U8();
        if (count == 0)
            throw new ProtocolException("110CN item-link chat requires at least one link");
        var links = new byte[count][];
        for (int i = 0; i < count; i++)
            links[i] = reader.Raw(ItemLinkBytes).ToArray();

        string text = Decode(reader.Block(4096));
        reader.End();
        return new(kind, target, slot, links, text, targetName, server);
    }

    // 110CN item-link records are opaque 240-byte (0xF0) pass-through blocks; legacy 206-byte blobs
    // are strictly rejected rather than guessed into unverified internal offsets.
    public static void ValidateItemLink(ReadOnlySpan<byte> link240)
    {
        if (link240.Length != ItemLinkBytes)
            throw new ProtocolException($"110CN item-link record must be {ItemLinkBytes} bytes");
    }

    public static void ValidateItemLinksBlob(ReadOnlySpan<byte> linksBlob)
    {
        if (linksBlob.Length < 1 || linksBlob[0] == 0 || linksBlob.Length != 1 + linksBlob[0] * ItemLinkBytes)
            throw new ProtocolException($"Invalid 110CN item-link blob; expected 1 + count * {ItemLinkBytes} bytes");
    }

    public static byte[] PackItemLinks(IReadOnlyList<byte[]> links240)
    {
        ArgumentNullException.ThrowIfNull(links240);
        if (links240.Count is 0 or > byte.MaxValue)
            throw new ProtocolException("110CN item-link list requires 1 to 255 entries");

        byte[] packed = new byte[1 + links240.Count * ItemLinkBytes];
        packed[0] = (byte)links240.Count;
        int offset = 1;
        for (int i = 0; i < links240.Count; i++)
        {
            byte[]? entry = links240[i];
            if (entry is null)
                throw new ProtocolException("110CN item-link entry must not be null");
            ValidateItemLink(entry);
            entry.CopyTo(packed.AsSpan(offset, ItemLinkBytes));
            offset += ItemLinkBytes;
        }
        return packed;
    }

    // Native N356 (0x144b09b80, helper 0x144b078a0): area/ordinary/party chat with 240B item links.
    // U8(kind < 0x53) + U16(senderId) + U8(flag < 0xFA) + [U8(count) + count * Raw(240)]
    // + DSTR(message, max=256) + DSTR(guildLabel, max=17). No trailing U32.
    public static byte[] LinkedAreaNotice(
        byte kind,
        ushort senderId,
        IReadOnlyList<byte[]> links240,
        string message,
        string guildLabel = "",
        byte flag = 1)
        => LinkedAreaNotice(kind, senderId, PackItemLinks(links240), message, guildLabel, flag);

    public static byte[] LinkedAreaNotice(
        byte kind,
        ushort senderId,
        ReadOnlySpan<byte> linksBlob,
        string message,
        string guildLabel = "",
        byte flag = 1)
    {
        if (kind >= MaxChatKindExclusive)
            throw new ProtocolException("110CN N356 chat kind exceeds consumer limit");
        if (flag >= MaxChatFlagExclusive)
            throw new ProtocolException("110CN N356 chat flag exceeds consumer limit");
        ValidateItemLinksBlob(linksBlob);

        var writer = new PacketWriter(1024 + linksBlob.Length)
            .U8(kind)
            .U16(senderId)
            .U8(flag)
            .Raw(linksBlob);
        WriteText(writer, message, 256, itemLabels: true);
        WriteText(writer, guildLabel, 17);
        return writer.Bytes();
    }

    // Native N357 (0x144b09f90, helper 0x144b078a0): private/guild chat with 240B item links.
    // U8(kind < 0x53) + U8(result) + [kind==6: U8(0)+U8(0)] + DSTR(speaker, max=31) + U8(flag < 0xFA)
    // + [U8(count) + count * Raw(240)] + [if result==0: DSTR(message, max=256) + DSTR(guildLabel, max=17)].
    // Unlike N65, kind==38 has NO trailing peer DSTR; unlike N12, there is NO trailing U32.
    public static byte[] LinkedPrivateNotice(
        byte kind,
        byte result,
        string speaker,
        IReadOnlyList<byte[]> links240,
        string message,
        string guildLabel = "",
        byte flag = 1)
        => LinkedPrivateNotice(kind, result, speaker, PackItemLinks(links240), message, guildLabel, flag);

    public static byte[] LinkedPrivateNotice(
        byte kind,
        byte result,
        string speaker,
        ReadOnlySpan<byte> linksBlob,
        string message,
        string guildLabel = "",
        byte flag = 1)
    {
        if (kind >= MaxChatKindExclusive)
            throw new ProtocolException("110CN N357 chat kind exceeds consumer limit");
        if (flag >= MaxChatFlagExclusive)
            throw new ProtocolException("110CN N357 chat flag exceeds consumer limit");
        ValidateItemLinksBlob(linksBlob);

        var writer = new PacketWriter(1024 + linksBlob.Length)
            .U8(kind)
            .U8(result);
        if (kind == 6)
            writer.U8(0).U8(0);
        WriteText(writer, speaker, 31);
        writer.U8(flag).Raw(linksBlob);
        if (result == 0)
        {
            WriteText(writer, message, 256, itemLabels: true);
            WriteText(writer, guildLabel, 17);
        }
        return writer.Bytes();
    }

    // Native N358 (0x4b09530..0x4b0969b, helper 0x4b078a0):
    // U8(kind < 0x53) + U8(flag1=1) + U8(flag2=0) + U8(channel) + U16(senderId)
    // + DSTR(senderName, max=30) + [U8(count) + count * Raw(240)] + DSTR(message, max=512) + DSTR(guildName, max=17).
    public static byte[] LinkedMegaphoneNotice(
        byte kind,
        byte channel,
        ushort senderId,
        string senderName,
        IReadOnlyList<byte[]> links240,
        string message,
        string guildName = "",
        byte flag1 = 1,
        byte flag2 = 0)
        => LinkedMegaphoneNotice(kind, channel, senderId, senderName, PackItemLinks(links240), message, guildName, flag1, flag2);

    public static byte[] LinkedMegaphoneNotice(
        byte kind,
        byte channel,
        ushort senderId,
        string senderName,
        ReadOnlySpan<byte> linksBlob,
        string message,
        string guildName = "",
        byte flag1 = 1,
        byte flag2 = 0)
    {
        if (kind >= MaxChatKindExclusive)
            throw new ProtocolException("110CN N358 megaphone kind exceeds consumer limit");
        ValidateItemLinksBlob(linksBlob);

        var writer = new PacketWriter()
            .U8(kind)
            .U8(flag1)
            .U8(flag2)
            .U8(channel)
            .U16(senderId);
        WriteText(writer, senderName, 30);
        writer.Raw(linksBlob);
        WriteText(writer, message, 512, itemLabels: true);
        WriteText(writer, guildName, 17);
        return writer.Bytes();
    }

    // Native N103 (0x3fb2400, Table 0 reg 0x3fc2b2f):
    // U32(nativeSerial) + U32(satietyValue) + U16(actorId) = 10B.
    // Matches 100-cap LocalSpecialAssetsPackets.Satiety (8B: U32 serial + U32 value) plus trailing U16 actorId.
    public static byte[] PetSatiety(uint nativeSerial, byte satiety, ushort actorId)
    {
        if (nativeSerial == 0 || satiety > 100 || actorId == 0)
            throw new ProtocolException("Invalid 110CN creature satiety notification");
        return new PacketWriter(PetSatietyNoticeBytes)
            .U32(nativeSerial)
            .U32(satiety)
            .U16(actorId)
            .Bytes();
    }

    public static byte[] PetSatietyFrom100(ReadOnlySpan<byte> legacyN103Body, ushort actorId)
    {
        if (legacyN103Body.Length != LegacyPetSatietyNoticeBytes)
            throw new ProtocolException($"Legacy N103 satiety body must be {LegacyPetSatietyNoticeBytes} bytes");
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(legacyN103Body.Slice(0, 4));
        uint satiety = BinaryPrimitives.ReadUInt32LittleEndian(legacyN103Body.Slice(4, 4));
        if (serial == 0 || satiety > 100 || actorId == 0)
            throw new ProtocolException("Invalid 110CN creature satiety notification");
        return new PacketWriter(PetSatietyNoticeBytes)
            .Raw(legacyN103Body)
            .U16(actorId)
            .Bytes();
    }

    // Native C368 (0x428a944, cipher slot 4, block size 16):
    // U8(block 0..1) + U32(300) + Raw(300) + U8(accountWide 0..1) = 306B (padded to 320B on the wire).
    // Note: 306B with accountWide==0 zero-padded to 320B is bit-identical to 305B 100-cap padded to 320B.
    public static int? TryQuickChatSaveLength(ReadOnlySpan<byte> body)
    {
        const int legacyLength = 5 + LocalQuickChatPackets.BlockLength;
        if (body.Length < legacyLength) return null;
        if (body.Length == QuickChatSaveBytes && body[QuickChatSaveBytes - 1] <= 1)
            return QuickChatSaveBytes;
        if (body.Length > QuickChatSaveBytes && body[QuickChatSaveBytes - 1] == 1)
            return QuickChatSaveBytes;
        return legacyLength;
    }

    public static Client110QuickChatSaveRequest ReadQuickChatSave(ReadOnlySpan<byte> body)
    {
        const int legacyLength = 5 + LocalQuickChatPackets.BlockLength;
        if (body.Length is not (legacyLength or QuickChatSaveBytes)
            || body[0] > 1
            || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)) != LocalQuickChatPackets.BlockLength
            || !LocalQuickChatPackets.ValidBlock(body.Slice(5, LocalQuickChatPackets.BlockLength)))
            throw new ProtocolException("Invalid 110CN quick chat block index, length, or slot termination");

        bool accountWide = false;
        if (body.Length == QuickChatSaveBytes)
        {
            byte flag = body[QuickChatSaveBytes - 1];
            if (flag > 1)
                throw new ProtocolException("Invalid 110CN quick chat account-wide flag");
            accountWide = flag == 1;
        }
        return new(body[0], ImmutableArray.CreateRange(body.Slice(5, LocalQuickChatPackets.BlockLength).ToArray()), accountWide);
    }

    // Native N24 (0x3ffcc30..0x3ffd870, Table 2 reg 0x4010e5f):
    // U32(town) + U32(area) + U16(count) + count * [U16(id) + U16(x) + U16(y) + U8(dir) + U8(state) + U8(1)].
    // Multi-actor companion to Client110EntryPackets.Town(LocalCharacterView).
    public static byte[] TownSnapshot(uint town, uint area, IReadOnlyList<LocalCharacterView> actors)
    {
        ArgumentNullException.ThrowIfNull(actors);
        if (actors.Count > ushort.MaxValue)
            throw new ProtocolException("110CN town snapshot actor count exceeds U16 boundary");

        int byteCount = 10 + actors.Count * TownActorEntryBytes;
        if (byteCount > WireRules.MaximumFrameBytes)
            throw new ProtocolException("110CN town snapshot exceeds maximum frame length");

        var writer = new PacketWriter(byteCount)
            .U32(town)
            .U32(area)
            .U16((ushort)actors.Count);

        var ids = new HashSet<ushort>();
        for (int i = 0; i < actors.Count; i++)
        {
            var actor = actors[i];
            ArgumentNullException.ThrowIfNull(actor);
            if (actor.Id == 0 || !ids.Add(actor.Id))
                throw new ProtocolException("110CN town snapshot contains an invalid or duplicate character ID");
            writer.U16(actor.Id)
                .U16(actor.X)
                .U16(actor.Y)
                .U8(actor.Direction)
                .U8(actor.AreaState)
                .U8(1);
        }
        return writer.Bytes();
    }

    /// <summary>
    /// 110CN 原生城镇移动与动作状态广播 N546 (ENUM_NOTIPACKET_USER_STATE_MOTION, DNF.exe RVA 0x400f9c0)。
    /// 15B: U16(actorId) + U16(x) + U16(y) + U8(grid[1..9]) + U16(speed) + U8(visualState) + U16(stateParam) + U8(0) + U16(0)。
    /// </summary>
    public static byte[] MotionNotice(
        ushort actorId,
        ushort x,
        ushort y,
        byte gridDirection,
        ushort speed,
        byte visualState = 0,
        ushort stateParameter = 0)
    {
        if (actorId == 0)
            throw new ProtocolException("110CN N546 town motion requires a character ID");
        if (gridDirection is < 1 or > 9)
            throw new ProtocolException("110CN N546 town motion grid direction must be 1 to 9");

        return new PacketWriter(MotionNoticeBytes)
            .U16(actorId)
            .U16(x)
            .U16(y)
            .U8(gridDirection)
            .U16(speed)
            .U8(visualState)
            .U16(stateParameter)
            .U8(0)
            .U16(0)
            .Bytes();
    }

    // Native N2 Mode 3 (0x430019f -> 0x4307ff0) verified header/prefix shell:
    // U8(3) + U16(count) + U8(serverGroup) + U8(channel) + Raw(67B header at 0x4308098)
    // + U16(id) + U64(exp) + U32(92) + Raw(92B stats) + U8(equipSlotMask).
    // Does NOT fabricate unverified post-ActorRow extended inspection blocks (0x43081f5..).
    public static void ValidateMode3Header(ReadOnlySpan<byte> header67)
    {
        if (header67.Length != Mode3HeaderBytes)
            throw new ProtocolException($"110CN N2 Mode 3 header must be {Mode3HeaderBytes} bytes");
    }

    public static byte[] CreateMode3Header(ReadOnlySpan<byte> header67 = default)
    {
        if (header67.IsEmpty)
            return new byte[Mode3HeaderBytes];
        ValidateMode3Header(header67);
        return header67.ToArray();
    }

    public static byte[] Mode3ShellPrefix(LocalCharacterView character, ReadOnlySpan<byte> header67 = default)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaxCharacterJob || character.Level == 0
            || character.Stats is null || character.Stats.Length != LocalEntryPackets.StatsBytes)
            throw new ProtocolException("Invalid 110CN Mode 3 character projection");

        byte[] header = CreateMode3Header(header67);
        return new PacketWriter(Mode3MinimumPrefixBytes)
            .U8(Mode3SubMode)
            .U16(1)
            .U8(character.ServerGroup)
            .U8(character.Channel)
            .Raw(header)
            .U16(character.Id)
            .U64(character.Experience)
            .U32(LocalEntryPackets.StatsBytes)
            .Raw(character.Stats)
            .U8(character.EquipmentSlotMask)
            .Bytes();
    }

    public static bool TryValidateMode3Prefix(ReadOnlySpan<byte> body)
    {
        if (body.Length < Mode3MinimumPrefixBytes) return false;
        if (body[0] != Mode3SubMode) return false;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2));
        if (count == 0) return false;
        int idOffset = Mode3OuterPrefixBytes + Mode3HeaderBytes;
        ushort actorId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(idOffset, 2));
        if (actorId == 0) return false;
        int statsLenOffset = idOffset + 2 + 8;
        uint statsLen = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(statsLenOffset, 4));
        return statsLen == LocalEntryPackets.StatsBytes;
    }

    private static bool TrySkipBlock(ReadOnlySpan<byte> body, ref int pos, int maxBytes)
    {
        if (pos + 4 > body.Length) return false;
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos, 4));
        if (len > (uint)maxBytes || len > (uint)(body.Length - pos - 4)) return false;
        pos += 4 + (int)len;
        return true;
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return TextEncoding.GetString(bytes); }
        catch (DecoderFallbackException) { throw new ProtocolException("Invalid 110CN native chat text encoding"); }
    }

    private static PacketWriter WriteText(PacketWriter writer, string text, int capacity, bool itemLabels = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length >= capacity || text.Any(c => char.IsControl(c) && !(itemLabels && c == '\u007f')))
            throw new ProtocolException("Native 110CN chat string exceeds its consumer capacity");
        try { return writer.Block(TextEncoding.GetBytes(text)); }
        catch (EncoderFallbackException) { throw new ProtocolException("Invalid 110CN native chat string"); }
    }
}
