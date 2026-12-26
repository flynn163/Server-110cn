using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

public sealed record Client110WeeklyDungeonInfoRequest(
    byte ServerGroup,
    byte DungeonType,
    string[] CharacterNames);

public sealed record Client110WeeklyDungeonCharacterRow(
    string CharacterName,
    int[] WeeklyUsed,
    int[] DailyUsed,
    byte[] CanEnter,
    int[] RewardUsed);

/// <summary>
/// 110CN 冒险团「每周地下城信息」协议编解码：
/// - C782 / ACK782 (ENUM_CMDPACKET_REQUEST_WEEKLY_DUNGEON_INFO, DNF.exe 0x2a8ab00 / 0x3f97ac0)
/// - C783 (ENUM_CMDPACKET_SET_WEEKLY_DUNGEON_INFO_CONFIG, DNF.exe 0x2a8b3e0, one-way 5B)
/// - N706 (ENUM_NOTIPACKET_WEEKLY_DUNGEON_INFO, DNF.exe 0x4010a20 -> 0x2a81700, per-char 0x24C struct)
/// - N708 (ENUM_NOTIPACKET_WEEKLY_DUNGEON_INFO_CONFIG, DNF.exe 0x3ff0e40 -> 0x2a8b4d0, 5B)
/// </summary>
public static class Client110WeeklyDungeonPackets
{
    public const ushort RequestInfoOpcode = 782;
    public const ushort SetConfigOpcode = 783;
    public const ushort InfoNoticeOpcode = 706;
    public const ushort ConfigNoticeOpcode = 708;

    public const int ColumnCount = 5;
    public const int SlotCount = 44;
    public const int CharacterStructBytes = 0x24C; // 588B
    public const int UnloadedSentinel = -100;      // 0xFFFFFF9C
    public const byte UnselectedColumn = 0xFF;
    public const int MaxCharacterNameBytes = 30;
    public const int MaxCharactersPerNotice = 40;

    private static readonly Encoding NameEncoding = CreateNameEncoding();

    private static Encoding CreateNameEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936);
    }

    /// <summary>
    /// 计算 C782 的逻辑载荷长度：U8(serverGroup) + U8(dungeonType) + U8(charCount) + charCount * (U32 len + GB18030 bytes)。
    /// </summary>
    public static int? TryRequestInfoLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3)
            return null;
        int count = body[2];
        int offset = 3;
        for (int i = 0; i < count; i++)
        {
            if (offset + 4 > body.Length)
                return null;
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
            if (len > MaxCharacterNameBytes || offset + 4 + (int)len > body.Length)
                return null;
            offset += 4 + (int)len;
        }
        return offset;
    }

    public static Client110WeeklyDungeonInfoRequest ReadRequestInfo(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3)
            throw new ProtocolException("Invalid 110CN weekly dungeon info request (C782): too short");
        byte serverGroup = body[0];
        byte dungeonType = body[1];
        int count = body[2];
        var names = new string[count];
        int offset = 3;
        for (int i = 0; i < count; i++)
        {
            if (offset + 4 > body.Length)
                throw new ProtocolException("Invalid 110CN weekly dungeon info request (C782): truncated string length");
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
            offset += 4;
            if (len > MaxCharacterNameBytes || offset + (int)len > body.Length)
                throw new ProtocolException("Invalid 110CN weekly dungeon info request (C782): invalid string block");
            names[i] = len == 0
                ? string.Empty
                : NameEncoding.GetString(body.Slice(offset, (int)len)).TrimEnd('\0');
            offset += (int)len;
        }
        return new Client110WeeklyDungeonInfoRequest(serverGroup, dungeonType, names);
    }

    public static ImmutableArray<byte> ReadSetConfig(ReadOnlySpan<byte> body)
    {
        if (body.Length < ColumnCount)
            throw new ProtocolException("Invalid 110CN weekly dungeon config save (C783): expected 5 bytes");
        return ImmutableArray.Create(body[0], body[1], body[2], body[3], body[4]);
    }

    /// <summary>
    /// ACK782 成功应答（U8(1)）；客户端收到后立即返回，实际数据由 N706 推送。
    /// </summary>
    public static byte[] RequestInfoSuccessAck() => [1];

    /// <summary>
    /// N708 冒险团每周地下城表头 5 列配置下发（5B）。
    /// </summary>
    public static byte[] ConfigNotice(ReadOnlySpan<byte> columns)
    {
        if (columns.Length != ColumnCount)
            throw new ArgumentException($"Expected {ColumnCount} column bytes.", nameof(columns));
        return columns.ToArray();
    }

    /// <summary>
    /// N706 冒险团每周地下城角色进度列表下发：
    /// U8(serverGroup) + U8(charCount) + charCount * (U32 nameLen + GB18030 name + 588B struct)。
    /// </summary>
    public static byte[] InfoNotice(byte serverGroup, IReadOnlyList<Client110WeeklyDungeonCharacterRow> rows)
    {
        if (rows.Count > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(rows), "Single N706 frame supports at most 255 characters.");

        var encodedNames = new byte[rows.Count][];
        int totalBytes = 2;
        for (int i = 0; i < rows.Count; i++)
        {
            byte[] nameBytes = EncodeCharacterName(rows[i].CharacterName);
            encodedNames[i] = nameBytes;
            totalBytes += 4 + nameBytes.Length + CharacterStructBytes;
        }

        byte[] buffer = new byte[totalBytes];
        buffer[0] = serverGroup;
        buffer[1] = (byte)rows.Count;
        int offset = 2;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            byte[] nameBytes = encodedNames[i];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), (uint)nameBytes.Length);
            offset += 4;
            nameBytes.CopyTo(buffer, offset);
            offset += nameBytes.Length;

            Span<byte> entry = buffer.AsSpan(offset, CharacterStructBytes);
            WriteInt32Array(entry[0x000..0x0B0], row.WeeklyUsed);
            WriteInt32Array(entry[0x0B0..0x160], row.DailyUsed);
            WriteByteArray(entry[0x160..0x18C], row.CanEnter);
            WriteInt32Array(entry[0x18C..0x23C], row.RewardUsed);
            // +0x23C..+0x24B trailing 16 bytes remain zero-initialized.
            offset += CharacterStructBytes;
        }

        return buffer;
    }

    private static byte[] EncodeCharacterName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return [];
        byte[] raw = NameEncoding.GetBytes(name);
        if (raw.Length <= MaxCharacterNameBytes)
            return raw;
        return raw[..MaxCharacterNameBytes];
    }

    private static void WriteInt32Array(Span<byte> target, int[]? source)
    {
        for (int i = 0; i < SlotCount; i++)
        {
            int val = source is not null && i < source.Length ? source[i] : 0;
            BinaryPrimitives.WriteInt32LittleEndian(target[(i * 4)..], val);
        }
    }

    private static void WriteByteArray(Span<byte> target, byte[]? source)
    {
        for (int i = 0; i < SlotCount; i++)
        {
            target[i] = source is not null && i < source.Length ? source[i] : (byte)0;
        }
    }
}
