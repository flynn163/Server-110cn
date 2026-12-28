using System.Text;

namespace Serve100.Protocol;

/// <summary>110CN C1499 公会排行榜查询请求（4B）。</summary>
public readonly record struct Client110SearchGuildRankingRequest(
    byte QueryMode,
    byte RankCategory,
    ushort PageNo);

/// <summary>110CN ACK1499 单条公会排行视图（80B / 0x50B）。</summary>
public sealed record Client110GuildRankingEntryView(
    uint GuildKey,
    uint Rank,
    float Score,
    uint MarkPacked,
    string GuildName,
    string MasterName,
    ushort GuildLevelOrMembers,
    byte StatusFlag = 0,
    byte ExtraFlag = 0);

/// <summary>110CN C1500 公会成员个人积分查询请求（9 + nameByteLen B）。</summary>
public readonly record struct Client110MemberRankingScoreRequest(
    uint GuildKey,
    byte ServerId,
    string MemberCharName);

/// <summary>110CN ACK1294 单条公会红包视图（44B / 0x2CB）。</summary>
public sealed record Client110GuildHongbaoRowView(
    uint HongbaoUid,
    int ItemId,
    string SenderName,
    byte StateFlag,
    uint RemainOrTotalAmount);

/// <summary>110CN ACK1296 单条公会红包领取历史视图（36B / 0x24B）。</summary>
public sealed record Client110GuildHongbaoTakeRowView(
    byte IndexOrRank,
    string TakerCharName,
    uint TakenAmount,
    byte Flag = 0);

/// <summary>
/// 110CN 公会 P2 社交扩展协议编解码器：
/// 公会排名（C1498/1499/1500 + N1438）、公会红包（C1294/1297 + ACK1296/1298 + N1256）、
/// 公会规格与新人活动（C1299/1300 + N1241/1242）及个人公会硬币同步（N1714）。
/// 所有字节偏移、浮点类型与非对称失败包长均严格对照 DNF.exe 静态反汇编实证。
/// </summary>
public static class Client110GuildSocialExtPackets
{
    // 公会排名
    public const ushort JoinedGuildRankingOpcode = 1498;
    public const ushort SearchGuildRankingOpcode = 1499;
    public const ushort MemberRankingScoreOpcode = 1500;
    public const ushort RankerGuildNoticeOpcode = 1438;

    // 公会红包
    public const ushort HongbaoListOpcode = 1294;
    public const ushort HongbaoHistoryOpcode = 1296;
    public const ushort GiveHongbaoOpcode = 1297;
    public const ushort TakeHongbaoOpcode = 1298;
    public const ushort TakableHongbaoCountNoticeOpcode = 1256;

    // 公会规格 / 新人活动 + 硬币通知
    public const ushort SpecRewardOpcode = 1299;
    public const ushort SpecInfoOpcode = 1300;
    public const ushort NewbyMemberEventNoticeOpcode = 1241;
    public const ushort GuildSpecInfoNoticeOpcode = 1242;
    public const ushort GuildMemberCoinNoticeOpcode = 1714;

    // 客户端栈缓冲区安全上限
    public const int JoinedGuildRankingPayloadBytes = 116; // 0x74
    public const int SearchGuildRankingRowBytes = 80;      // 0x50
    public const int MemberRankingScorePayloadBytes = 160; // 0xA0
    public const int MemberRankingScoreSlotsPerTab = 13;
    public const int HongbaoListRowBytes = 44;             // 0x2C
    public const int MaxHongbaoListEntries = 500;          // 0x1F4 栈硬上限
    public const int HongbaoHistoryRowBytes = 36;          // 0x24
    public const int MaxHongbaoHistoryEntries = 30;
    public const int GiveHongbaoUninitHeaderBytes = 13;    // C1297 [0..12] 未初始化栈头
    public const int GiveHongbaoRequestBytes = 18;         // 0x12

    private static readonly Encoding StrictDecodeEncoding = CreateStrictEncoding();
    private static readonly Encoding SafeEncodeEncoding = CreateSafeEncoding();

    private static Encoding CreateStrictEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static Encoding CreateSafeEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?"));
    }

    // ======================== 公会排名（C1498 / C1499 / C1500 / N1438） ========================

    /// <summary>读取 C1498（2B：U16 param）。</summary>
    public static ushort ReadJoinedGuildRanking(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort param = reader.U16();
        reader.End();
        return param;
    }

    /// <summary>编码 ACK1498 成功包（严格 117B = U8(1) + 116B 结构体）。</summary>
    public static byte[] JoinedGuildRankingAck(uint guildRank = 0, uint previousRank = 0)
    {
        var writer = new PacketWriter(1 + JoinedGuildRankingPayloadBytes);
        writer.U8(1);
        writer.U32(guildRank);
        writer.U32(previousRank);
        WriteZeros(writer, JoinedGuildRankingPayloadBytes - 8);
        return writer.Bytes();
    }

    /// <summary>编码 ACK1498 成功包（严格 117B = U8(1) + 116B 原始结构体）。</summary>
    public static byte[] JoinedGuildRankingAck(ReadOnlySpan<byte> payload116)
    {
        if (payload116.Length != JoinedGuildRankingPayloadBytes)
            throw new ProtocolException($"ACK1498 payload must be exactly {JoinedGuildRankingPayloadBytes} bytes");
        return new PacketWriter(1 + JoinedGuildRankingPayloadBytes)
            .U8(1)
            .Raw(payload116)
            .Bytes();
    }

    /// <summary>编码 ACK1498 对称失败包（3B）。</summary>
    public static byte[] JoinedGuildRankingFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>读取 C1499（4B：U8 queryMode + U8 rankCategory + U16 pageNo）。</summary>
    public static Client110SearchGuildRankingRequest ReadSearchGuildRanking(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte queryMode = reader.U8();
        byte rankCategory = reader.U8();
        ushort pageNo = reader.U16();
        reader.End();
        return new(queryMode, rankCategory, pageNo);
    }

    /// <summary>
    /// 编码 ACK1499 成功包（6 + 80 * count B）。
    /// 注意：单条 +0x08 积分字段为 IEEE-754 单精度浮点 F32（客户端以 cvttss2si 读取），严禁写 I32！
    /// </summary>
    public static byte[] SearchGuildRankingAck(
        byte queryMode,
        ushort totalPages,
        IReadOnlyList<Client110GuildRankingEntryView> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = Math.Min(entries.Count, ushort.MaxValue);
        var writer = new PacketWriter(6 + count * SearchGuildRankingRowBytes);
        writer.U8(1);
        writer.U8(queryMode);
        writer.U16(totalPages);
        writer.U16((ushort)count);

        for (int i = 0; i < count; i++)
        {
            var entry = entries[i] ?? throw new ProtocolException("ACK1499 ranking entry must not be null");
            writer.U32(entry.GuildKey);                                    // +0x00 (4B)
            writer.U32(entry.Rank);                                        // +0x04 (4B)
            writer.U32(BitConverter.SingleToUInt32Bits(entry.Score));      // +0x08 (4B F32 IEEE-754)
            writer.U8(entry.StatusFlag);                                   // +0x0C (1B)
            WriteZeros(writer, 3);                                         // +0x0D (3B reserved)
            writer.U32(entry.MarkPacked);                                  // +0x10 (4B)
            WriteFixedCp936(writer, entry.GuildName, 23);                  // +0x14 (23B char[23])
            WriteFixedCp936(writer, entry.MasterName, 30);                 // +0x2B (30B char[30])
            writer.U8(0);                                                  // +0x49 (1B pad)
            writer.U16(entry.GuildLevelOrMembers);                         // +0x4A (2B)
            writer.U8(entry.ExtraFlag);                                    // +0x4C (1B)
            WriteZeros(writer, 3);                                         // +0x4D (3B tailPad) -> 总计 0x50 = 80B
        }

        return writer.Bytes();
    }

    /// <summary>编码 ACK1499 对称失败包（3B）。</summary>
    public static byte[] SearchGuildRankingFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>读取 C1500（9 + nameByteLen B：U32 guildKey + U8 serverId + DSTR(64) memberCharName）。</summary>
    public static Client110MemberRankingScoreRequest ReadMemberRankingScore(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        uint guildKey = reader.U32();
        byte serverId = reader.U8();
        string charName = ReadCp936Block(ref reader, 64);
        reader.End();
        return new(guildKey, serverId, charName);
    }

    /// <summary>编码 ACK1500 成功包（严格 161B = U8(1) + 160B 结构体：U32 rank + 3 × I32[13]）。</summary>
    public static byte[] MemberRankingScoreAck(
        uint memberRank,
        ReadOnlySpan<int> tab2Scores = default,
        ReadOnlySpan<int> tab0Scores = default,
        ReadOnlySpan<int> tab1Scores = default)
    {
        var writer = new PacketWriter(1 + MemberRankingScorePayloadBytes);
        writer.U8(1);
        writer.U32(memberRank);                    // +0x00 (4B)
        WriteFixedScoreBlock(writer, tab2Scores);  // +0x04 (52B = 13 × I32)
        WriteFixedScoreBlock(writer, tab0Scores);  // +0x38 (52B = 13 × I32)
        WriteFixedScoreBlock(writer, tab1Scores);  // +0x6C (52B = 13 × I32) -> 总计 0xA0 = 160B
        return writer.Bytes();
    }

    /// <summary>编码 ACK1500 对称失败包（3B）。</summary>
    public static byte[] MemberRankingScoreFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>编码 N1438 排名公会荣誉通知（1B：1/2/3 加载对应名次特效，其余忽略）。</summary>
    public static byte[] RankerGuildNotice(byte rankerTier) => [rankerTier];

    // ======================== 公会红包（C1294 / ACK1296 / C1297 / ACK1298 / N1256） ========================

    /// <summary>读取 C1294 空包体（0B，兼容 110CN ECB 块零填充）。</summary>
    public static void ReadHongbaoList(ReadOnlySpan<byte> body)
    {
        if (body.IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("C1294 expected empty body");
    }

    /// <summary>编码 ACK1294 成功包（15 + 44 * count B，硬上限 500 条）。</summary>
    public static byte[] HongbaoListAck(
        IReadOnlyList<Client110GuildHongbaoRowView> entries,
        ushort maxOrRemainTakeCount = 5,
        uint todayTakenCount = 0,
        uint todayGivenCount = 0)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = Math.Min(entries.Count, MaxHongbaoListEntries);
        var writer = new PacketWriter(15 + count * HongbaoListRowBytes);
        writer.U8(1);                        // +0 (1B)
        writer.U16(maxOrRemainTakeCount);    // +1 (2B)
        writer.U32(todayTakenCount);         // +3 (4B)
        writer.U32(todayGivenCount);         // +7 (4B)
        writer.I32(count);                   // +11 (4B)

        for (int i = 0; i < count; i++)
        {
            var entry = entries[i] ?? throw new ProtocolException("ACK1294 hongbao entry must not be null");
            writer.U32(entry.HongbaoUid);                   // +0x00 (4B)
            writer.I32(entry.ItemId);                       // +0x04 (4B)
            WriteFixedCp936(writer, entry.SenderName, 28);  // +0x08 (28B char[28])
            WriteZeros(writer, 3);                          // +0x24 (3B reserved)
            writer.U8(entry.StateFlag);                     // +0x27 (1B: 1=已领/历史, !=1=可领)
            writer.U32(entry.RemainOrTotalAmount);          // +0x28 (4B) -> 总计 0x2C = 44B
        }

        return writer.Bytes();
    }

    /// <summary>
    /// 编码 ACK1294 非对称失败包（⚠️ 严格 7B = U8(0) + U16(error) + U32(0)）。
    /// 客户端 0x2b9831c 在失败分支仍额外 ReadU32，必须补足 4B 零字节以防后续流错位！
    /// </summary>
    public static byte[] HongbaoListFailed(ushort error = 0)
        => new PacketWriter(7).U8(0).U16(error).U32(0).Bytes();

    /// <summary>编码 ACK1296 成功包（5 + 36 * count B，上限 30 条）。</summary>
    public static byte[] HongbaoHistoryAck(IReadOnlyList<Client110GuildHongbaoTakeRowView> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = Math.Min(rows.Count, MaxHongbaoHistoryEntries);
        var writer = new PacketWriter(5 + count * HongbaoHistoryRowBytes);
        writer.U8(1);       // +0 (1B)
        writer.I32(count);  // +1 (4B)

        for (int i = 0; i < count; i++)
        {
            var row = rows[i] ?? throw new ProtocolException("ACK1296 history row must not be null");
            writer.U8(row.IndexOrRank);                       // +0x00 (1B)
            WriteFixedCp936(writer, row.TakerCharName, 30);   // +0x01 (30B char[30])
            writer.U32(row.TakenAmount);                      // +0x1F (4B)
            writer.U8(row.Flag);                              // +0x23 (1B) -> 总计 0x24 = 36B
        }

        return writer.Bytes();
    }

    /// <summary>
    /// 编码 ACK1296 非对称失败包（⚠️ 严格 7B = U8(0) + U16(error) + U32(0)）。
    /// 客户端 0x2b97ed2 在失败分支仍额外 ReadU32，必须补足 4B 零字节！
    /// </summary>
    public static byte[] HongbaoHistoryFailed(ushort error = 0)
        => new PacketWriter(7).U8(0).U16(error).U32(0).Bytes();

    /// <summary>
    /// 读取 C1297 发红包请求（18B：⚠️ 跳过 [0..12] 13B 未初始化栈头，+13 U32 itemId +17 U8 shareCount）。
    /// </summary>
    public static (uint ItemId, byte ShareCount) ReadGiveHongbao(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        _ = reader.Raw(GiveHongbaoUninitHeaderBytes); // 跳过客户端未初始化 13B 栈头，严禁校验
        uint itemId = reader.U32();                   // +13 (+0x0D)
        byte shareCount = reader.U8();                // +17 (+0x11)
        reader.End();
        return (itemId, shareCount);
    }

    /// <summary>编码 ACK1297 成功包（13B = U8(1) + U32 innerResult + U32 itemId + U32 remainGiveCount）。</summary>
    public static byte[] GiveHongbaoAck(uint innerResult, uint itemId, uint remainGiveCount)
        => new PacketWriter(13)
            .U8(1)
            .U32(innerResult)
            .U32(itemId)
            .U32(remainGiveCount)
            .Bytes();

    /// <summary>编码 ACK1297 对称失败包（3B）。</summary>
    public static byte[] GiveHongbaoFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>编码 ACK1298 成功包（13B = U8(1) + U32 innerResult + U32(0) + U32 rewardAmount）。</summary>
    public static byte[] TakeHongbaoAck(uint innerResult, uint rewardAmount)
        => new PacketWriter(13)
            .U8(1)
            .U32(innerResult)
            .U32(0)
            .U32(rewardAmount)
            .Bytes();

    /// <summary>编码 ACK1298 对称失败包（3B）。</summary>
    public static byte[] TakeHongbaoFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>编码 N1256 可领红包数量通知（8B = I32 takableCount + I32 todayTakenCount）。</summary>
    public static byte[] TakableHongbaoCountNotice(int takableCount, int todayTakenCount)
        => new PacketWriter(8)
            .I32(takableCount)
            .I32(todayTakenCount)
            .Bytes();

    // ======================== 公会规格 / 新人活动（C1299 / C1300 / N1241 / N1242） + N1714 ========================

    /// <summary>读取 C1299 规格活动领奖请求（2B：U16 rewardIndex）。</summary>
    public static ushort ReadSpecReward(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort rewardIndex = reader.U16();
        reader.End();
        return rewardIndex;
    }

    /// <summary>编码 ACK1299 成功包（1B：[1]）。</summary>
    public static byte[] SpecRewardAck() => [1];

    /// <summary>编码 ACK1299 对称失败包（3B）。</summary>
    public static byte[] SpecRewardFailed(ushort error = 0) => Rejected3B(error);

    /// <summary>读取 C1300 空包体（0B，兼容 110CN ECB 块零填充）。</summary>
    public static void ReadSpecInfo(ReadOnlySpan<byte> body)
    {
        if (body.IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("C1300 expected empty body");
    }

    /// <summary>编码 ACK1300 成功包（1B NOOP：[1]，界面数据刷新靠紧随的 N1242 + N1241）。</summary>
    public static byte[] SpecInfoAck() => [1];

    /// <summary>编码 N1241 新人/规格活动资格与已领状态通知（2 + 2 * count B）。</summary>
    public static byte[] NewbyMemberEventNotice(bool isEligible, IReadOnlyList<(byte SpecId, bool IsRewarded)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int count = Math.Min(items.Count, byte.MaxValue);
        var writer = new PacketWriter(2 + count * 2);
        writer.U8(isEligible ? (byte)1 : (byte)0);
        writer.U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            writer.U8(item.SpecId);
            writer.U8(item.IsRewarded ? (byte)1 : (byte)0);
        }
        return writer.Bytes();
    }

    /// <summary>编码 N1242 公会规格进度通知（1 + 3 * count B）。</summary>
    public static byte[] GuildSpecInfoNotice(IReadOnlyList<(byte SpecId, ushort CurrentValue)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int count = Math.Min(items.Count, byte.MaxValue);
        var writer = new PacketWriter(1 + count * 3);
        writer.U8((byte)count);
        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            writer.U8(item.SpecId);
            writer.U16(item.CurrentValue);
        }
        return writer.Bytes();
    }

    /// <summary>
    /// 编码 N1714 周贡献度换算公会硬币发放弹窗通知（4B：U32 rewardedCoins；DNF.exe 0x4a62540 直接 OpenDialog(0x1ec) 弹窗，非静默余额包）。
    /// </summary>
    public static byte[] GuildMemberCoinNotice(uint guildMemberCoin)
        => new PacketWriter(4).U32(guildMemberCoin).Bytes();

    // ======================== 通用辅助 ========================

    private static byte[] Rejected3B(ushort error)
        => new PacketWriter(3).U8(0).U16(error).Bytes();

    private static void WriteFixedScoreBlock(PacketWriter writer, ReadOnlySpan<int> scores)
    {
        for (int i = 0; i < MemberRankingScoreSlotsPerTab; i++)
            writer.I32(i < scores.Length ? scores[i] : 0);
    }

    private static void WriteZeros(PacketWriter writer, int count)
    {
        if (count <= 0) return;
        Span<byte> zeros = count <= 128 ? stackalloc byte[count] : new byte[count];
        zeros.Clear();
        writer.Raw(zeros);
    }

    private static string ReadCp936Block(ref PacketReader reader, int maxBytes)
    {
        var raw = reader.Block(maxBytes);
        try
        {
            return StrictDecodeEncoding.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw new ProtocolException("Invalid CP936 string in 110CN guild social packet");
        }
    }

    /// <summary>
    /// 将字符串按 CP936/GB18030 安全写入定长 NUL 结尾缓冲区（确保至少保留末尾 1B '\0'，且不在多字节字符中间截断）。
    /// </summary>
    private static void WriteFixedCp936(PacketWriter writer, string? value, int fixedSize)
    {
        if (fixedSize <= 0)
            return;

        Span<byte> buffer = fixedSize <= 64 ? stackalloc byte[fixedSize] : new byte[fixedSize];
        buffer.Clear();

        if (!string.IsNullOrEmpty(value) && fixedSize > 1)
        {
            int maxContentBytes = fixedSize - 1;
            int written = 0;
            Span<char> charBuf = stackalloc char[2];
            Span<byte> encodedBuf = stackalloc byte[8];

            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (char.IsControl(ch))
                    continue;

                int charCount = 1;
                charBuf[0] = ch;
                if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    charBuf[1] = value[++i];
                    charCount = 2;
                }

                int byteCount = SafeEncodeEncoding.GetBytes(charBuf[..charCount], encodedBuf);
                if (written + byteCount > maxContentBytes)
                    break;

                encodedBuf[..byteCount].CopyTo(buffer[written..]);
                written += byteCount;
            }
        }

        writer.Raw(buffer);
    }
}
