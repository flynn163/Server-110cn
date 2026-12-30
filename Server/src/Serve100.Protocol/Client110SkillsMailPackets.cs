using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110ReceiveMailRequest(byte Tab, long[] ClaimIds);

public sealed record Client110MailRow(long MailId, long ClaimId, int SenderCharacterId, string Sender, string Body,
    uint Gold, uint Created, LocalBagItemView? Attachment = null, bool Read = false, bool Saved = false,
    bool Deleted = false, bool GoldClaimed = false, bool AttachmentClaimed = false);

/// <summary>
/// Native 110CN skills and mailbox packet layouts whose wire format differs from Serve100 100-cap:
/// - N376 / C439 command lock block: 1024B payload (1028B length-prefixed; 0x144288b20 / 0x14428a38c)
/// - ACK 331 manual command save: [1] (1B) on success, [0, errLo, errHi] (3B) on failure (0x143f9e560)
/// - C96 / ACK 96 open mailbox: 1B U8(tab) / 4B U8(1)+U8(tab)+U16(notLoaded) (0x144afc757 / 0x143f8a950)
/// - C95 / ACK 95 receive mail: leading U8(tab) + U32(cnt) + cnt*I64 / cnt*(I64+I64+U32) (0x144af7cf1 / 0x144afe897 / 0x143f8a770)
/// - N97 mail list: embeds 188B ItemRow (0xBC) instead of 153B (0x1440080c0)
/// - ACK 324 recipient lookup: 4 trailing U8 flags instead of 3 (0x143f8f100)
/// </summary>
public static class Client110SkillsMailPackets
{
    public const int CommandLockBytes = 1024;
    public const int LegacyCommandLockBytes = 512;
    public const int CommandLockPacketBytes = 1028;
    public const int SkillAdditionalDataSlots = 5;
    public const int SkillAdditionalDataBytes = 20;
    public const int MaximumMailClaimCount = 100;

    public const ushort ReceiveMailOpcode = 95;
    public const ushort OpenMailboxOpcode = 96;
    public const ushort MailListNoticeOpcode = 97;
    public const ushort MailStateChangeOpcode = 134;
    public const ushort FedExMailStateChangeOpcode = 2086;
    public const ushort FedExMailListNoticeOpcode = 2345;
    public const ushort RecipientLookupOpcode = 324;
    public const ushort ManualCommandSaveOpcode = 331;
    public const ushort ManualCommandAllDefaultOpcode = 332;
    public const ushort CommandLockNoticeOpcode = 376;
    public const ushort CommandLockSaveOpcode = 439;
    public const ushort SkillAdditionalDataOpcode = 1904;
    public const ushort SkillAdditionalDataNoticeOpcode = 2079;

    private static readonly Encoding MailTextEncoding = CreateEncoding(54936);
    private static readonly Encoding RecipientTextEncoding = CreateEncoding(54936);

    private static Encoding CreateEncoding(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // Native N376 (0x144288b20): enforces ReadU32(len) == 0x400 before ReadRaw(0x400).
    // C439/N376 stores one signed word per style. N2 copies the choices into
    // byte fields and applies them to skill 197 independently of its learned level.
    public static (byte First, byte Second) AttackTypes(ReadOnlySpan<byte> stored)
    {
        if (stored.IsEmpty) return default;
        if (stored.Length is not (LegacyCommandLockBytes or CommandLockBytes))
            throw new ProtocolException("Invalid attack conversion configuration");
        static byte Choice(ushort value) => value <= 2 ? (byte)value : (byte)0;
        return (Choice(BinaryPrimitives.ReadUInt16LittleEndian(stored)),
            Choice(BinaryPrimitives.ReadUInt16LittleEndian(stored[2..])));
    }

    public static byte[] CommandLockNotice(ReadOnlySpan<byte> flags1024)
    {
        if (flags1024.Length != CommandLockBytes)
            throw new ProtocolException($"110CN skill command lock block must be {CommandLockBytes} bytes");
        return new PacketWriter(CommandLockPacketBytes).U32(CommandLockBytes).Raw(flags1024).Bytes();
    }

    // Zero-extends a 100-cap 512B command lock snapshot into the 110CN 1024B block (1028B wire body).
    public static byte[] CommandLockNoticeFromLegacy(ReadOnlySpan<byte> flags512)
    {
        if (flags512.Length != LegacyCommandLockBytes)
            throw new ProtocolException($"Legacy skill command lock snapshot must be {LegacyCommandLockBytes} bytes");
        byte[] expanded = new byte[CommandLockBytes];
        flags512.CopyTo(expanded);
        return CommandLockNotice(expanded);
    }

    // Emits a stored 1024B 110CN block verbatim or zero-extends a legacy 512B block.
    public static byte[] CommandLockNoticeFromStored(ReadOnlySpan<byte> stored)
    {
        if (stored.Length == CommandLockBytes)
            return CommandLockNotice(stored);
        return CommandLockNoticeFromLegacy(stored);
    }

    // Native C439 (0x14428a38c): WriteLenBytes(0x400) -> U32(1024) + Raw[1024] = 1028B.
    public static byte[] ReadCommandLockSave(ReadOnlySpan<byte> body)
    {
        if (body.Length != CommandLockPacketBytes
            || BinaryPrimitives.ReadUInt32LittleEndian(body) != CommandLockBytes)
            throw new ProtocolException("110CN skill command lock save requires a 1024-byte length-prefixed block");
        return body[4..].ToArray();
    }

    // Native C1904 (ENUM_CMDPACKET_SKILL_ADDITIONAL_DATA, DNF.exe 0x144a3c002..0x144a3c065):
    // Fixed 20B payload = 5 * [U16 skillId, U8 enabled, U8 pad]. Expects no ACK.
    public static byte[] ReadSkillAdditionalData(ReadOnlySpan<byte> body)
    {
        if (body.Length != SkillAdditionalDataBytes)
            throw new ProtocolException($"110CN skill additional data must be {SkillAdditionalDataBytes} bytes");
        return body.ToArray();
    }

    // Native N2079 (ENUM_NOTIPACKET_SKILL_ADDITIONAL_DATA, DNF.exe 0x143feb890..0x143febad5):
    // Fixed 20B payload = 5 * [U16 skillId, U8 enabled, U8 pad]. Replaces the client vector.
    public static byte[] SkillAdditionalDataNotice(ReadOnlySpan<byte> data20)
    {
        if (data20.Length != SkillAdditionalDataBytes)
            throw new ProtocolException($"110CN skill additional data notice must be {SkillAdditionalDataBytes} bytes");
        return data20.ToArray();
    }

    // Native ACK 331 (0x143f9e560): 0 stream reads; success is [1], failure uses dispatcher [0, errLo, errHi].
    public static byte[] ManualCommandAccepted() => [1];

    public static byte[] ManualCommandRejected(ushort err = 0) => [0, (byte)err, (byte)(err >> 8)];

    // Native C332 (ENUM_CMDPACKET_SKILL_COMMAND_ALL_DEFAULT, DNF.exe 0x145575c10): 0-byte empty body.
    // Native ACK 332 (0x143f9e4d0): checks dl != 0 then refreshes UI via 0x1455778c0; no extra stream reads.
    public static void ReadManualCommandAllDefault(ReadOnlySpan<byte> body)
    {
        if (!body.IsEmpty)
            throw new ProtocolException("110CN skill command all-default request must have an empty body");
    }

    public static byte[] ManualCommandAllDefaultAccepted() => [1];

    public static byte[] ManualCommandAllDefaultRejected(ushort err = 0) => [0, (byte)err, (byte)(err >> 8)];

    // Exact logical length for C331 (U8 cnt + cnt * [U16 id + U8 keyLen + keyLen * U8]) for codec padding trimming.
    public static int? TryManualCommandSaveLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 1) return null;
        int count = body[0];
        if (count > 64) return null;
        int at = 1;
        for (int i = 0; i < count; i++)
        {
            if (at + 3 > body.Length) return null;
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(at, 2));
            int keyCount = body[at + 2];
            at += 3;
            if (id == 0 || keyCount > 8 || at + keyCount > body.Length) return null;
            at += keyCount;
        }
        return at;
    }

    // Exact logical length for C29 skill training (U8 tree + U8 cnt + cnt*4B + U8 mode + 4B auto-checksum tail).
    public static int? TrySkillTrainingLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3 || body[0] is not (0 or 1 or 255)) return null;
        int count = body[1];
        if (count == 0) return null;
        int baseLength = 3 + 4 * count;
        int withChecksumTail = baseLength + 4;
        if (withChecksumTail <= body.Length) return withChecksumTail;
        return baseLength <= body.Length ? baseLength : null;
    }

    // Native C96 (0x144afc757): 1-byte tab index (0 = ordinary mailbox).
    public static byte ReadOpenMailbox(ReadOnlySpan<byte> body)
    {
        if (body.Length != 1)
            throw new ProtocolException("110CN open mailbox request must contain 1 byte");
        return body[0];
    }

    // Native ACK 96 (0x143f8a950): U8(1) + U8(tab) + U16(notLoaded) = 4B.
    public static byte[] OpenMailboxAccepted(byte tab, ushort notLoaded = 0)
        => new PacketWriter(4).U8(1).U8(tab).U16(notLoaded).Bytes();

    // Native N2345 (ENUM_NOTIPACKET_FEDEX_POSTAL_LIST, DNF.exe 0x144004e80 -> 0x1440056a9 -> 0x1440057d7):
    // Empty FedEx/courier tab list is strictly 5 bytes: U8(summaryCount=0) + U16(notLoaded=0) + U16(mailCount=0).
    public static byte[] EmptyFedExMailList() => [0, 0, 0, 0, 0];

    // Native C95 (0x144af7cf1 single / 0x144afe897 batch): U8(tab) + U32(count) + count * I64(claimId).
    public static Client110ReceiveMailRequest ReadReceiveMail(ReadOnlySpan<byte> body)
    {
        if (body.Length < 5)
            throw new ProtocolException("110CN receive mail header is truncated");

        var reader = new PacketReader(body);
        byte tab = reader.U8();
        uint count = reader.U32();
        if (count is < 1 or > MaximumMailClaimCount || body.Length != 5 + count * 8)
            throw new ProtocolException("110CN receive mail count or length mismatch");

        long[] ids = new long[count];
        var seen = new HashSet<long>((int)count);
        for (int i = 0; i < ids.Length; i++)
        {
            long id = reader.I64();
            if (id <= 0 || !seen.Add(id))
                throw new ProtocolException("110CN receive mail claim identity is invalid or duplicated");
            ids[i] = id;
        }
        reader.End();
        return new Client110ReceiveMailRequest(tab, ids);
    }

    // Exact logical length for C95 (5 + count * 8) so Client110PacketCodec can strip block padding.
    public static int? TryReceiveMailLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 5) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
        if (count is < 1 or > MaximumMailClaimCount) return null;
        int logicalLength = 5 + (int)count * 8;
        return logicalLength <= body.Length ? logicalLength : null;
    }

    // Native ACK 95 (0x143f8a770): U8(1) + U8(tab) + U32(count) + count * [I64(mailId) + I64(claimId) + U32(0)].
    public static byte[] ReceiveMailAccepted(byte tab, IReadOnlyList<(long MailId, long ClaimId)> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        if (claims.Count is < 1 or > MaximumMailClaimCount)
            throw new ProtocolException("110CN receive mail reply count is invalid");

        var writer = new PacketWriter(6 + claims.Count * 20)
            .U8(1).U8(tab).U32((uint)claims.Count);
        foreach (var (mailId, claimId) in claims)
        {
            if (mailId <= 0 || claimId <= 0)
                throw new ProtocolException("110CN receive mail reply identity is invalid");
            writer.I64(mailId).I64(claimId).U32(0);
        }
        return writer.Bytes();
    }

    // Exact logical length for C134 mail state update (U32 cnt + cnt * I64 + U16 state = 6 + cnt * 8).
    public static int? TryMailStateChangeLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 6) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count is < 1 or > MaximumMailClaimCount) return null;
        int logicalLength = 6 + (int)count * 8;
        return logicalLength <= body.Length ? logicalLength : null;
    }

    // Native N97 (0x1440080c0): single-page convenience overload for Client110MailRow.
    public static byte[] MailList(IReadOnlyList<Client110MailRow> mails, ushort notLoaded = 0)
    {
        ArgumentNullException.ThrowIfNull(mails);
        var entries = new List<MailEntry>(mails.Count);
        foreach (var row in mails)
        {
            if (row is null)
                throw new ProtocolException("110CN mail list contains a null row");

            LocalMailAttachmentView[] attachments;
            long? goldClaimId = null;
            if (row.Attachment is { } item)
            {
                if (row.ClaimId <= 0)
                    throw new ProtocolException("110CN mail attachment requires a positive ClaimId");
                attachments = [new LocalMailAttachmentView(row.ClaimId, LocalEquipmentSelectionPackets.CommerceView(item), row.AttachmentClaimed)];
            }
            else
            {
                attachments = [];
                if (row.ClaimId > 0) goldClaimId = row.ClaimId;
            }

            var view = new LocalMailView(row.MailId, row.Sender, row.Body, row.Gold, row.Created, attachments,
                row.Read, row.Saved, row.Deleted, row.GoldClaimed)
            {
                SenderCharacterId = row.SenderCharacterId
            };
            entries.Add(new MailEntry(view, goldClaimId));
        }

        var pages = EncodeMailboxPages(entries, notLoaded);
        if (pages.Count != 1)
            throw new ProtocolException("110CN mail list requires multiple continuation packets");
        return pages[0];
    }

    // Native N97 (0x1440080c0): single-page and multi-page projections from existing Serve100 LocalMailView.
    public static byte[] Mailbox(IReadOnlyList<LocalMailView> all)
    {
        var pages = MailboxPages(all);
        if (pages.Count != 1)
            throw new ProtocolException("110CN mailbox requires multiple continuation packets");
        return pages[0];
    }

    public static IReadOnlyList<byte[]> MailboxPages(IReadOnlyList<LocalMailView> all, int notLoaded = 0)
    {
        ArgumentNullException.ThrowIfNull(all);
        var entries = new List<MailEntry>(all.Count);
        foreach (var mail in all)
        {
            if (mail is null)
                throw new ProtocolException("110CN mailbox contains a null letter");
            entries.Add(new MailEntry(mail, null));
        }
        return EncodeMailboxPages(entries, notLoaded);
    }

    // Native ACK 324 (0x143f8f100):
    // U8(1) + DSTR(name, max=20) + U8(group) + U16(level) + U8(job) + U8(growType) + 4x U8(0).
    // The third trailing flag ([rbp-0x40] > 0) triggers a block-send popup, so all 4 trailing bytes must be 0.
    public static byte[] RecipientFound(string name, byte group, ushort level, byte job, byte growType)
    {
        ArgumentNullException.ThrowIfNull(name);
        byte[] bytes = EncodeRecipientName(name, 19);
        if (bytes.Length == 0)
            throw new ProtocolException("Recipient name is empty");
        return new PacketWriter(34)
            .U8(1).Block(bytes).U8(group).U16(level).U8(job).U8(growType)
            .Raw([0, 0, 0, 0])
            .Bytes();
    }

    private readonly record struct MailEntry(LocalMailView View, long? GoldClaimId);

    private static IReadOnlyList<byte[]> EncodeMailboxPages(IReadOnlyList<MailEntry> all, int notLoaded)
    {
        if (notLoaded < 0)
            throw new ProtocolException("110CN mailbox overflow is negative");

        var mails = all
            .Where(m => !m.View.Deleted)
            .OrderByDescending(m => m.View.Created)
            .ThenByDescending(m => m.View.Id)
            .ToArray();
        if (mails.Length > MaximumMailClaimCount
            || mails.Any(m => m.View.Id <= 0 || m.View.SenderCharacterId < 0)
            || mails.Select(m => m.View.Id).Distinct().Count() != mails.Length)
            throw new ProtocolException("110CN mailbox letter count or identity invalid");

        var bodies = new List<byte[]>();
        var group = new List<LocalMailView>();
        var identities = new HashSet<long>();
        var summaries = new List<(LocalMailView Mail, LocalMailAttachmentView? Attachment, bool Gold, long? GoldClaimId)>();

        foreach (var entry in mails)
        {
            var mail = entry.View;
            int incoming = Math.Max(mail.Attachments.Count(a => !a.Claimed), !mail.GoldClaimed && mail.Gold > 0 ? 1 : 0);
            if (incoming > 255)
                throw new ProtocolException("A mailbox letter exceeds the native summary page capacity");
            if (summaries.Count + incoming > 255) Flush();

            int added = 0;
            foreach (var attachment in mail.Attachments.Where(a => !a.Claimed))
                summaries.Add((mail, attachment, added++ == 0 && !mail.GoldClaimed, null));
            if (added == 0 && !mail.GoldClaimed && mail.Gold > 0)
                summaries.Add((mail, null, true, entry.GoldClaimId));
            group.Add(mail);
        }
        if (group.Count > 0 || bodies.Count == 0) Flush();
        return bodies;

        void Flush()
        {
            var writer = new PacketWriter()
                .U8(checked((byte)summaries.Count))
                .U8(bodies.Count == 0 ? (byte)0 : (byte)1);
            foreach (var (mail, attachment, gold, goldClaimId) in summaries)
            {
                long claim = attachment?.ClaimId ?? goldClaimId ?? mail.Id;
                if (claim <= 0 || !identities.Add(claim))
                    throw new ProtocolException("110CN mailbox claim identity invalid or duplicated");

                writer.I64(claim).I32(mail.SenderCharacterId).Block(EncodeMailText(mail.Sender, 29))
                    .U32(gold ? LocalCommercePackets.GoldView(mail.Gold) : 0);

                byte[] core188;
                if (attachment is null)
                {
                    core188 = new byte[Client110AssetsPackets.ItemRowBytes];
                    core188[93] = 255;
                }
                else
                {
                    byte[] core153 = LocalEquipmentSelectionPackets.NativeRow(attachment.Item);
                    if (attachment.Odd is { } odd)
                    {
                        if (odd.Raw.IsDefault || odd.Raw.Length != Client110AssetsPackets.LegacyItemRowBytes
                            || !odd.Raw.AsSpan(0, 119).SequenceEqual(core153.AsSpan(0, 119)))
                            throw new ProtocolException("Mail odd preview differs from its complete native item core");
                        core188 = Client110AssetsPackets.ExpandItemRow(odd.Raw.AsSpan());
                    }
                    else
                    {
                        core188 = Client110AssetsPackets.ExpandItemRow(core153, attachment.Client110Extension);
                    }
                }

                writer.U32(attachment?.Item.TemplateId ?? 0)
                    .U8(attachment is null ? (byte)0 : (byte)1)
                    .U32(BinaryPrimitives.ReadUInt32LittleEndian(core188.AsSpan(6)))
                    .U16(BinaryPrimitives.ReadUInt16LittleEndian(core188.AsSpan(11)))
                    .U8(core188[10])
                    .U32(BinaryPrimitives.ReadUInt32LittleEndian(core188.AsSpan(14)))
                    .U8(core188[18])
                    .U8(core188[19])
                    .U16(BinaryPrimitives.ReadUInt16LittleEndian(core188.AsSpan(20)))
                    .Raw(core188)
                    .U32(0)
                    .I64(mail.Id)
                    .U8(0);
            }

            writer.U16(checked((ushort)Math.Min(short.MaxValue, notLoaded)))
                .U16(checked((ushort)group.Count));
            foreach (var mail in group)
            {
                writer.I64(mail.Id)
                    .I32(mail.SenderCharacterId)
                    .Block(EncodeMailText(mail.Sender, 29))
                    .Block(EncodeMailText(mail.Body, 511))
                    .U32(mail.Created)
                    .U16(mail.Saved ? (ushort)3 : mail.Read ? (ushort)2 : (ushort)1)
                    .U8(0);
            }

            bodies.Add(writer.Bytes());
            summaries.Clear();
            group.Clear();
        }
    }

    private static byte[] EncodeMailText(string text, int maximum)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains('\0'))
            throw new ProtocolException("Mail text contains NUL");
        try
        {
            var writer = new PacketWriter(maximum);
            int used = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                byte[] bytes = MailTextEncoding.GetBytes(rune.ToString());
                if (used + bytes.Length > maximum) break;
                writer.Raw(bytes);
                used += bytes.Length;
            }
            return writer.Bytes();
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException("Mail text encoding invalid");
        }
    }

    private static byte[] EncodeRecipientName(string text, int maximum)
    {
        if (text.Contains('\0'))
            throw new ProtocolException("Recipient name contains NUL");
        byte[] bytes;
        try
        {
            bytes = RecipientTextEncoding.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException("Recipient name is not GBK encodable");
        }
        if (bytes.Length > maximum)
            throw new ProtocolException("Recipient name exceeds native byte capacity");
        return bytes;
    }
}
