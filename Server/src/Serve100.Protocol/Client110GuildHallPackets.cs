using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>110CN 公会大厅操作请求（C1762，69B）。</summary>
public sealed record Client110GuildHallRequest(
    uint Action,
    uint NpcId,
    uint Arg0,
    uint[] TrainerActiveIds);

/// <summary>110CN 扩展公会信息覆盖项（用于构造融合 N70，避免 Protocol 层反向依赖 Game 层）。</summary>
public sealed record Client110GuildInfoOverrides(
    string NameOverride,
    uint Mark32,
    IReadOnlyList<string>? GradeNames,
    IReadOnlyList<uint>? GradePermissions,
    uint ReformClass,
    uint ReformLevel,
    ulong Experience,
    uint TodayGuildExperience,
    uint PublicFunds,
    uint GuildCrystal,
    uint? LegacyFundOverride = null,
    uint CreateTime = 0,
    uint RecommendedChannelServerGroup = 0,
    uint RecommendedChannelId = 0,
    string? MasterName = null);

/// <summary>
/// 110CN 公会大厅 8 NPC、福利、训练官 Buff、待机贡献与个人公会硬币全套协议编解码器。
/// 严格对齐 DNF.exe（ImageBase 0x140000000）实证逆向规格 spec_p0.md。
/// </summary>
public static class Client110GuildHallPackets
{
    public const ushort HallPopupOpcode = 1761;
    public const ushort HallActionOpcode = 1762;
    public const ushort MemberCoinNoticeOpcode = 1714;
    public const ushort NpcInfoNoticeOpcode = 1818;
    public const ushort NpcInfoAllNoticeOpcode = 1819;
    public const ushort NpcBenefitNoticeOpcode = 1820;
    public const ushort NpcBenefitAllNoticeOpcode = 1821;
    public const ushort TrainerBuffNoticeOpcode = 1822;
    public const ushort WaitContribNoticeOpcode = 1823;

    public const uint FirstHallNpcId = 400001060u;
    public const uint LastHallNpcId = 400001067u;
    public const int HallNpcCount = 8;
    public const int CommonBenefitSlots = 40;
    public const int IndividualBenefitSlots = 50;
    public const int TrainerBuffSlotCount = 16;
    public const int TrainerMaxActiveSlots = 12;

    private static readonly string[] DefaultGradeNames = ["", "会长", "副会长", "高级会员", "普通会员", "新进会员"];
    private static readonly Encoding TextEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    /// <summary>
    /// 解析 110CN C1762（固定 69B）：跳过 [0..12] 未初始化栈前缀，+13 U32 action(1..6)，
    /// +17 U32 npcId（仅 action 1/2 要求非 0，严禁拒绝 action 3/4/5/6 的 npcId==0），
    /// action 2/3/4/5 读 +21 U32；action 6 读 +21..+68 共 12 个 U32。
    /// </summary>
    public static Client110GuildHallRequest ReadHallAction110(ReadOnlySpan<byte> body)
    {
        if (body.Length != 69)
            throw new ProtocolException("Invalid 110CN guild hall action length");

        uint action = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(13, 4));
        uint npcId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17, 4));

        if (action is < 1 or > 6)
            throw new ProtocolException("Invalid 110CN guild hall action type");

        if (action is 1 or 2 && npcId == 0)
            throw new ProtocolException("Guild hall upgrade/contract action requires a non-zero NPC ID");

        uint arg0 = 0;
        uint[] trainerActiveIds = [];

        if (action is 2 or 3 or 4 or 5)
        {
            arg0 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(21, 4));
        }
        else if (action == 6)
        {
            var active = new List<uint>(TrainerMaxActiveSlots);
            for (int i = 0; i < TrainerMaxActiveSlots; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(21 + i * 4, 4));
                if (id != 0)
                    active.Add(id);
            }
            trainerActiveIds = active.ToArray();
        }

        return new Client110GuildHallRequest(action, npcId, arg0, trainerActiveIds);
    }

    /// <summary>ACK1762 成功分支（含业务错误码）：9B = U8(1) + U32(action) + U32(error)。</summary>
    public static byte[] HallActionResult(uint action, uint error = 0)
        => new PacketWriter(9).U8(1).U32(action).U32(error).Bytes();

    /// <summary>ACK1762 通用失败分支：3B = U8(0) + U16(error)。</summary>
    public static byte[] HallActionFailed(ushort error)
        => new PacketWriter(3).U8(0).U16(error).Bytes();

    /// <summary>N1818 单条 NPC 实时状态：固定 16B。</summary>
    public static byte[] NpcInfo(uint npcId, byte level, long upgradeEndsAt, long contractEndsAt)
    {
        if (npcId is < FirstHallNpcId or > LastHallNpcId)
            throw new ProtocolException("Invalid 110CN guild hall NPC ID");

        byte maxLevel = npcId <= 400001063u ? (byte)5 : (byte)4;
        if (level < 1 || level > maxLevel)
            throw new ProtocolException("Invalid 110CN guild hall NPC level");

        uint upgradeSec = ToUnix32(upgradeEndsAt);
        uint contractSec = ToUnix32(contractEndsAt);
        return new PacketWriter(16).U32(npcId).U32(level).U32(upgradeSec).U32(contractSec).Bytes();
    }

    /// <summary>N1819 全部 8 个大厅 NPC 快照：固定 128B（按 400001060..400001067 固定 8×16B，第 4 个 U32 写 contractEndsAt）。</summary>
    public static byte[] NpcInfoAll(IReadOnlyList<(uint NpcId, byte Level, long UpgradeEndsAt, long ContractEndsAt)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var byId = new Dictionary<uint, (byte Level, long UpgradeEndsAt, long ContractEndsAt)>(HallNpcCount);
        foreach (var row in rows)
        {
            if (row.NpcId is < FirstHallNpcId or > LastHallNpcId)
                throw new ProtocolException("Guild hall NPC snapshot contains an unknown NPC ID");
            byId[row.NpcId] = (row.Level, row.UpgradeEndsAt, row.ContractEndsAt);
        }

        var w = new PacketWriter(128);
        for (uint npcId = FirstHallNpcId; npcId <= LastHallNpcId; npcId++)
        {
            byte maxLevel = npcId <= 400001063u ? (byte)5 : (byte)4;
            if (byId.TryGetValue(npcId, out var row))
            {
                byte clampedLevel = Math.Clamp(row.Level, (byte)1, maxLevel);
                w.U32(npcId).U32(clampedLevel).U32(ToUnix32(row.UpgradeEndsAt)).U32(ToUnix32(row.ContractEndsAt));
            }
            else
            {
                w.U32(npcId).U32(1).U32(0).U32(0);
            }
        }

        return w.Bytes();
    }

    /// <summary>N1820 单条福利增量更新：固定 12B = U32(benefitId) + I16(countOrValue) + U16(0) + U32(expireAt)。</summary>
    public static byte[] BenefitInfo(uint benefitId, short countOrValue, long expireAt)
    {
        var w = new PacketWriter(12);
        WriteBenefitSlot(w, benefitId, countOrValue, expireAt);
        return w.Bytes();
    }

    /// <summary>
    /// N1821 全量福利快照：固定 1080B (0x438) = 前 40 项×12B (480B 公共) + 后 50 项×12B (600B 个人)。
    /// 客户端遇 benefitId==0 提前终止，因此有效项紧凑前置、剩余空槽填 0。
    /// </summary>
    public static byte[] BenefitInfoAll(
        IReadOnlyList<(uint BenefitId, short CountOrValue, long ExpireAt)> common,
        IReadOnlyList<(uint BenefitId, short CountOrValue, long ExpireAt)> individual)
    {
        ArgumentNullException.ThrowIfNull(common);
        ArgumentNullException.ThrowIfNull(individual);

        var w = new PacketWriter((CommonBenefitSlots + IndividualBenefitSlots) * 12);
        WriteBenefitSection(w, common, CommonBenefitSlots);
        WriteBenefitSection(w, individual, IndividualBenefitSlots);
        return w.Bytes();
    }

    /// <summary>N1822 训练官 Buff 16 槽位状态：固定 16B，长度非 16 抛 ProtocolException。</summary>
    public static byte[] TrainerBuffInfo(ReadOnlySpan<byte> states16)
    {
        if (states16.Length != TrainerBuffSlotCount)
            throw new ProtocolException("Trainer buff state snapshot must be exactly 16 bytes");

        byte[] copy = new byte[TrainerBuffSlotCount];
        for (int i = 0; i < TrainerBuffSlotCount; i++)
        {
            byte state = states16[i];
            if (state > 3)
                throw new ProtocolException("Trainer buff slot state must be in 0..3");
            copy[i] = state;
        }

        return copy;
    }

    /// <summary>N1823 公会大厅待机/等待贡献值：固定 4B。</summary>
    public static byte[] WaitContribInfo(uint waitContrib)
        => new PacketWriter(4).U32(waitContrib).Bytes();

    /// <summary>
    /// N1714 (ENUM_NOTIPACKET_GUILD_MEMBER_COIN, DNF.exe RVA 0x4a62540): 固定 4B U32 amount。
    /// 注意：客户端消费端直接调用 OpenDialog(0x1ec, 0, amount) 弹出“一周内累积的公会贡献度已换算为公会硬币发放”居中弹窗，
    /// 并非静默余额同步包！严禁在进城、刷图通关、捐献、购买福利或领红包时下发。
    /// </summary>
    public static byte[] MemberCoinInfo(uint guildCoin)
        => new PacketWriter(4).U32(guildCoin).Bytes();

    /// <summary>
    /// 构造融合 110CN 扩展字段的完整 N70：
    /// 支持 NameOverride、32 位会标 Mark32、自定义 6 档 GradeNames + GradePermissions、
    /// 110CN 23B 中间段、11B Tags/Recruitment 段及 29B Reform 段（含 reformState）。
    /// </summary>
    public static byte[] BuildGuildInfo110(
        LocalGuildView baseView,
        byte grade,
        Client110GuildInfoOverrides? ext,
        byte reformState = 0)
    {
        ArgumentNullException.ThrowIfNull(baseView);

        if (baseView.Id is 0 or uint.MaxValue || baseView.Contents.Count > byte.MaxValue)
            throw new ProtocolException("Invalid base guild view for 110CN N70");

        string guildName = !string.IsNullOrEmpty(ext?.NameOverride) ? ext.NameOverride : baseView.Name;
        uint mark = ext is not null && ext.Mark32 != 0 ? ext.Mark32 : baseView.Mark;
        uint legacyFund = ext?.LegacyFundOverride is { } lf ? Math.Max(lf, baseView.LegacyFund) : baseView.LegacyFund;
        ushort memberCount = (ushort)Math.Clamp(baseView.Members.Count, 1, ushort.MaxValue);

        var w = new PacketWriter();
        // 段 1: guildName + isMaster + unk74 + memberCount + unk7a
        WriteDynamicText(w, guildName, 50)
            .U8(grade == 1 ? (byte)1 : (byte)0)
            .U8(0)
            .U16(memberCount)
            .U8(0);

        // 段 2: notice + 3 flags
        w.Raw(LocalGuildServicesPackets.Notice(baseView.Notice))
            .U8(0).U8(0).U8(0);

        // 段 3: mark + legacyFund
        w.U32(mark).U32(legacyFund);

        // 段 4: masterName([g_Guild+0x50] -> 主面板皇冠会长名 [r15+0x728]) + customTitle + unk80 + promotion
        string masterName = !string.IsNullOrWhiteSpace(ext?.MasterName)
            ? ext.MasterName
            : !string.IsNullOrWhiteSpace(baseView.MasterName)
                ? baseView.MasterName
                : baseView.Members.FirstOrDefault(m => m.Grade == 1)?.Name ?? "";
        WriteDynamicText(w, masterName, 1024);
        WriteDynamicText(w, "", 17)
            .U16(0)
            .Raw(LocalGuildServicesPackets.Notice(baseView.Promotion));

        // 段 5: 6 × 28B 职位权限与名称（Raw 168B）
        for (int i = 0; i < 6; i++)
        {
            uint perm = ext?.GradePermissions is { Count: 6 } perms
                ? perms[i]
                : LocalGuildPackets.GradePermissions((byte)i);
            string gradeName = ext?.GradeNames is { Count: 6 } names && names[i] is not null
                ? names[i]
                : DefaultGradeNames[i];
            byte[] encoded = EncodeFixedCString(gradeName, 24);
            w.U32(perm).Raw(encoded);
        }

        // 段 6: contentsCount + contents (每项 10B)
        w.U8((byte)baseView.Contents.Count);
        foreach (var content in baseView.Contents)
            w.U8(content.Id).U32(content.State04).U8(content.State08).U32(content.State0C);

        // 段 7: 110CN 差异区（精确 23B = U32 + U8 + U32(serverGroup) + U32(recommendedChannel) + U32 + U32 + U16）
        // 实证 DNF.exe 0x4006ca3..0x4006cbf -> 0x4a671d0 写入 [g_Guild+0x3b8]=serverGroup、[g_Guild+0x3bc]=channelId；
        // 0x4a64920 -> 0x3a9a880 -> 0x61e6210 按 (serverGroup, channelId) 两层 map 查找推荐频道。
        uint recChannelId = ext?.RecommendedChannelId ?? 0u;
        uint recServerGroup = recChannelId > 0
            ? (ext?.RecommendedChannelServerGroup is > 0 and <= byte.MaxValue
                ? ext.RecommendedChannelServerGroup
                : Client110ChannelDirectoryPackets.DefaultServerGroup)
            : 0u;
        w.U32(0).U8(0).U32(recServerGroup).U32(recChannelId).U32(0).U32(0).U16(0);

        // 段 8: Tags/Recruitment 区（精确 11B = U8 + U8 + U32 + U8 + U32）
        uint createTime = ext?.CreateTime is > 0 ? ext.CreateTime : baseView.Created;
        w.U8(0).U8(0).U32(baseView.Tags).U8(baseView.RecruitmentMode).U32(createTime);

        // 段 9: Reform 区（精确 29B = U32 class + U32 level + U64 exp + U32 todayExp + U32 publicFunds + U32 guildCrystal + U8 state）
        uint reformClass = ext is not null ? Math.Min(ext.ReformClass, 4u) : (baseView.Reform?.Class ?? 0u);
        uint reformLevel = ext is not null ? Math.Clamp(ext.ReformLevel, 1u, 10u) : (baseView.Reform?.Level ?? 1u);
        ulong experience = ext is not null ? ext.Experience : (baseView.Reform?.Experience ?? 0ul);
        uint todayGuildExp = ext is not null ? ext.TodayGuildExperience : (baseView.Reform?.TodayGuildExperience ?? 0u);
        uint publicFunds = ext is not null ? ext.PublicFunds : (baseView.Reform?.PublicFunds ?? 0u);
        uint guildCrystal = ext is not null ? ext.GuildCrystal : (baseView.Reform?.GuildCrystal ?? 0u);
        byte finalState = reformState != 0 ? reformState : (baseView.Reform?.Mode ?? (byte)0);

        return w.U32(reformClass)
            .U32(reformLevel)
            .U64(experience)
            .U32(todayGuildExp)
            .U32(publicFunds)
            .U32(guildCrystal)
            .U8(finalState)
            .Bytes();
    }

    private static void WriteBenefitSection(
        PacketWriter writer,
        IReadOnlyList<(uint BenefitId, short CountOrValue, long ExpireAt)> rows,
        int slotCount)
    {
        int written = 0;
        for (int i = 0; i < rows.Count && written < slotCount; i++)
        {
            var row = rows[i];
            if (row.BenefitId == 0)
                continue;
            WriteBenefitSlot(writer, row.BenefitId, row.CountOrValue, row.ExpireAt);
            written++;
        }

        for (; written < slotCount; written++)
            writer.U32(0).U16(0).U16(0).U32(0);
    }

    private static void WriteBenefitSlot(PacketWriter writer, uint benefitId, short countOrValue, long expireAt)
    {
        writer.U32(benefitId)
            .U16(unchecked((ushort)countOrValue))
            .U16(0)
            .U32(ToUnix32(expireAt));
    }

    private static uint ToUnix32(long unixSeconds)
    {
        if (unixSeconds <= 0)
            return 0u;
        if (unixSeconds > uint.MaxValue)
            throw new ProtocolException("Unix timestamp exceeds 32-bit wire field range");
        return (uint)unixSeconds;
    }

    private static PacketWriter WriteDynamicText(PacketWriter writer, string value, int capacity)
    {
        byte[] bytes;
        try
        {
            bytes = TextEncoding.GetBytes(value);
        }
        catch (EncoderFallbackException)
        {
            throw new ProtocolException("Guild text cannot be encoded in GB18030");
        }

        if (bytes.Length >= capacity || value.Any(char.IsControl))
            throw new ProtocolException("Guild text exceeds native reader capacity");

        return writer.Block(bytes);
    }

    private static byte[] EncodeFixedCString(string value, int fixedLength)
    {
        byte[] buffer = new byte[fixedLength];
        if (string.IsNullOrEmpty(value))
            return buffer;

        int maxPayload = fixedLength - 1;
        int offset = 0;
        Span<char> singleChar = stackalloc char[1];
        Span<byte> scratch = stackalloc byte[8];
        foreach (char ch in value)
        {
            if (char.IsControl(ch))
                continue;
            singleChar[0] = ch;
            int byteCount;
            try
            {
                byteCount = TextEncoding.GetBytes(singleChar, scratch);
            }
            catch (EncoderFallbackException)
            {
                continue;
            }
            if (offset + byteCount > maxPayload)
                break;
            scratch[..byteCount].CopyTo(buffer.AsSpan(offset));
            offset += byteCount;
        }

        return buffer;
    }
}
