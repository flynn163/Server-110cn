using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110DailyAttendanceRequest(int Action, int Parameter);

public sealed record Client110EventSpecialReward681Request(int EventId, int Param0, int Param1, int Param2, int Param3 = 0);

public sealed record Client110EventCenterRequest(int Action, int Parameter);

public readonly record struct Client110EventCenterRedDot(uint EventId, byte Flag);

public sealed record Client110DailyAttendance2370Notice(
    int AccumulatedDays,
    int Tier0State,
    int Tier1State,
    int Tier2State,
    int Tier3State,
    int DisplayParam,
    bool TodayAttended,
    int ExtraFlag = 0);

public sealed record Client110HoneyTimeNotice(
    int DailyOnlineSeconds,
    uint DailyClaimedBitmap,
    int PeriodDays,
    uint PeriodClaimedBitmap,
    byte DailyFlag = 0,
    byte PeriodFlag = 0,
    byte PeriodLoopCount = 0,
    bool UpgradeMode = false);

public sealed record Client110WeeklyAttendance2208Notice(
    int TotalAttendedWeeks,
    int TotalRewardClaimedBitmap,
    IReadOnlyList<byte> AttendedWeekIndices,
    int DungeonClearCount,
    int BonusUsedCount,
    bool AttendedThisWeek,
    int WeeklyClaimedBitmap,
    int CurrentWeek,
    bool CanAttend,
    bool CanBonusAttend,
    bool CanClaimSpecialReward,
    int AuxField0 = 0);

/// <summary>
/// 110CN 每日签到(Event 2370 神界见面礼)、累积在线(Event 313 HoneyTime)、每周奔跑签到(Event 2208 TotalAttendance)
/// 以及活动中心总控(C2153/N2451)的精确线协议编解码器。
/// 全部字节偏移、长度与非对称失败包红线均基于 110CN DNF.exe (ImageBase 0x140000000) 反汇编实证。
/// </summary>
public static class Client110AttendanceEventPackets
{
    public const ushort DailyAttendanceEventId = 2370;        // 0x0942 神界见面礼
    public const ushort HoneyTimeEventId = 313;               // 0x0139 累积在线得好礼
    public const ushort WeeklyAttendanceEventId = 2208;       // 0x08A0 每周签到/奔跑
    public const ushort BattlePassCalendarEventId = 10014;    // 0x271E 活动中心战令日历入口

    public const ushort EventSpecialRewardOpcode = 681;       // C681(16B) / ACK681(45B成 / 47B败非对称红线!)
    public const ushort WeeklyAttendanceCommandOpcode = 1107; // C1107(13B) / ACK1107(5B成 / 3B败)
    public const ushort WeeklyAttendanceNoticeOpcode = 1084;  // N1084(463B = 0x1CF)
    public const ushort DailyAttendanceNoticeOpcode = 1198;   // N1198(37B for Event 2370)
    public const ushort DailyAttendanceCommandOpcode = 1288;  // C1288(21B) / ACK1288(6B成 / 3B败)
    public const ushort HoneyTimeNoticeOpcode = 1294;         // N1294(52B = 0x34)
    public const ushort EventCenterCommandOpcode = 2153;      // C2153(21B 无ACK)
    public const ushort FatigueMileageNoticeOpcode = 2171;    // N2171(4B U32, slot 1, RVA 0x3fd1390 刷图点数同步)
    public const ushort EventCenterNoticeOpcode = 2451;       // N2451(变长)

    public const int EventSpecialRewardRequestBytes = 16;
    public const int WeeklyAttendanceRequestBytes = 13;
    public const int DailyAttendanceRequestBytes = 21;
    public const int EventCenterRequestBytes = 21;
    public const int DailyAttendanceNoticeBytes = 37;
    public const int HoneyTimeNoticeBytes = 52;
    public const int WeeklyAttendanceNoticeBytes = 463;
    public const int FatigueMileageNoticeBytes = 4;

    // C1288 (slot 0, bs=16B, RVA 0x2ddddf0): 13B WriteStruct 头 + I32(action: 0每日/1累计) + I32(param: 0或0-based档位索引) = 21B.
    public static Client110DailyAttendanceRequest ReadDailyAttendance1288(ReadOnlySpan<byte> body)
    {
        var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(DailyAttendanceCommandOpcode, body, DailyAttendanceRequestBytes);
        if (trimmed.Length != DailyAttendanceRequestBytes)
            throw new ProtocolException("110CN C1288 daily attendance request must be 21 bytes");
        int action = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(13, 4));
        int param = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(17, 4));
        if (action is not (0 or 1) || param is < 0 or > 35)
            throw new ProtocolException("Invalid 110CN C1288 daily attendance action or parameter");
        return new Client110DailyAttendanceRequest(action, param);
    }

    // ACK1288 (RVA 0x2ddcb50): 成功 6B = U8(1) + I32(result: 0成功/1..3弹窗) + U8(flag); 失败 3B = U8(0) + U16(err).
    public static byte[] DailyAttendanceAccepted6(int result = 0, byte flag = 0)
        => new PacketWriter(6).U8(1).I32(result).U8(flag).Bytes();

    public static byte[] DailyAttendanceRejected3(ushort errorCode = 0)
        => Client110FestivalItemsPackets.Rejected3B(errorCode);

    // N1198 (slot 8, bs=8B, RVA 0x2cf6910 -> 0x2dde110 -> 0x2dde530): Event 2370 总长 37B:
    //   +0x00 I32(2370)
    //   +0x04 U8(0 = 32B短载荷)
    //   +0x05 I32(accumulatedDays -> this+0x480)
    //   +0x09..+0x18 I32[4](tierStates[0..3]: 0未达成/1可领/2已领)
    //   +0x19 I32(todayProgress -> this+0x478, 今日已完成任务次数)
    //   +0x1D I32(todayAttended != 0 -> this+0x4c8/0x498)
    //   +0x21 I32(highlightDayIndex -> this+0x4cc, 当日目标格子 0-based 索引)
    public static byte[] DailyAttendanceNotice1198(Client110DailyAttendance2370Notice state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new PacketWriter(DailyAttendanceNoticeBytes)
            .I32(DailyAttendanceEventId)
            .U8(0)
            .I32(Math.Clamp(state.AccumulatedDays, 0, 35))
            .I32(state.Tier0State)
            .I32(state.Tier1State)
            .I32(state.Tier2State)
            .I32(state.Tier3State)
            .I32(state.DisplayParam)
            .I32(state.TodayAttended ? 1 : 0)
            .I32(state.ExtraFlag)
            .Bytes();
    }

    // N1294 (slot 6, bs=8B, RVA 0x2ae7630): 严格 52B (0x34):
    //   组0 (9B):  I32(dailyOnlineSec) + U8(dailyFlag) + U32(dailyClaimedBitmap)
    //   组1 (10B): I32(periodDays) + U8(periodFlag) + U32(periodClaimedBitmap) + U8(periodLoopCount)
    //   组2 (11B): U8(0) + I32(0) + U8(0) + U32(0) + U8(0)
    //   尾 (22B):  U8(upgradeFlag) + U32(dailyOnlineSec) + 4*I32(claimedCounts) + U8(tailFlag)
    public static byte[] HoneyTimeNotice1294(Client110HoneyTimeNotice state)
    {
        ArgumentNullException.ThrowIfNull(state);
        int dailySec = Math.Max(0, state.DailyOnlineSeconds);
        int periodDays = Math.Max(0, state.PeriodDays);
        var writer = new PacketWriter(HoneyTimeNoticeBytes)
            .I32(dailySec)
            .U8(state.DailyFlag)
            .U32(state.DailyClaimedBitmap)
            .I32(periodDays)
            .U8(state.PeriodFlag)
            .U32(state.PeriodClaimedBitmap)
            .U8(state.PeriodLoopCount)
            .U8(0).I32(0).U8(0).U32(0).U8(0)
            .U8(state.UpgradeMode ? (byte)1 : (byte)0)
            .U32(checked((uint)dailySec));
        for (int i = 0; i < 4; i++)
            writer.I32((state.DailyClaimedBitmap & (1u << i)) != 0 ? 1 : 0);
        return writer.U8(0).Bytes();
    }

    // C1107 (slot 1, bs=8B, RVA 0x36bbd30): 13B WriteStruct 空体 (填充至 16B).
    public static void ReadWeeklyAttendance1107(ReadOnlySpan<byte> body)
    {
        var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(WeeklyAttendanceCommandOpcode, body, WeeklyAttendanceRequestBytes);
        if (trimmed.Length != WeeklyAttendanceRequestBytes && body.Length != 0)
            throw new ProtocolException("110CN C1107 weekly attendance request must be 13 bytes");
    }

    // ACK1107 (RVA 0x36b9ec0): 成功 5B = U8(1) + I32(errCode=0); 失败 3B = U8(0) + U16(err).
    public static byte[] WeeklyAttendanceAccepted5(int resultCode = 0)
        => new PacketWriter(5).U8(1).I32(resultCode).Bytes();

    public static byte[] WeeklyAttendanceRejected3(ushort errorCode = 0)
        => Client110FestivalItemsPackets.Rejected3B(errorCode);

    // C681 (slot 9, bs=16B, RVA 0x36bbeb1 / 0x21c7740 / 0x1497f50): 无 13B 头。
    // 常规 2208/368/518 为 8~16B（加密块对齐至 16B = 4*I32）；851 指定角色(0x1497f50)写 5*I32=20B（加密块对齐至 32B）。
    public static Client110EventSpecialReward681Request ReadEventSpecialReward681(ReadOnlySpan<byte> body)
    {
        if (body.Length is < 8 or > 32 || (body.Length % 4) != 0)
            throw new ProtocolException("110CN C681 event special reward request must be 8..32 bytes aligned to 4 bytes");
        int eventId = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        int p0 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4));
        int p1 = body.Length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8, 4)) : 0;
        int p2 = body.Length >= 16 ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(12, 4)) : 0;
        if (eventId == Client110GrowthSupportPackets.SongOfBladeEventId && p0 == 1 && body.Length < 20)
            throw new ProtocolException("110CN C681/851 designation requires the activity slot");
        int p3 = body.Length >= 20 ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(16, 4)) : 0;
        return new Client110EventSpecialReward681Request(eventId, p0, p1, p2, p3);
    }

    // ACK681 (RVA 0x3f5b1c0) —— 非对称失败红线:
    //   成功 45B = U8(1) + I32(eventId) + 10 * I32
    //   失败 47B = U8(0) + U16(errorCode) + I32(eventId) + 10 * I32 (严禁回 3B 或 7B!)
    public static byte[] EventSpecialReward681Accepted45(int eventId, ReadOnlySpan<int> values = default)
    {
        var writer = new PacketWriter(45).U8(1).I32(eventId);
        for (int i = 0; i < 10; i++)
            writer.I32(i < values.Length ? values[i] : 0);
        return writer.Bytes();
    }

    public static byte[] EventSpecialReward681Rejected47(int eventId, ushort errorCode = 0, ReadOnlySpan<int> values = default)
    {
        var writer = new PacketWriter(47).U8(0).U16(errorCode).I32(eventId);
        for (int i = 0; i < 10; i++)
            writer.I32(i < values.Length ? values[i] : 0);
        return writer.Bytes();
    }

    // N1084 (slot 6, bs=8B, RVA 0x36b9fa0 -> 0x36bc3b0): 严格 463B (0x1CF).
    public static byte[] WeeklyAttendanceNotice1084(Client110WeeklyAttendance2208Notice state)
    {
        ArgumentNullException.ThrowIfNull(state);
        byte[] body = new byte[WeeklyAttendanceNoticeBytes];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x00, 4), state.AuxField0);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x04, 4), Math.Clamp(state.TotalAttendedWeeks, 0, 20));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x08, 4), state.TotalRewardClaimedBitmap);
        // +0x0C..+0x19B (400B) 历史预留零区
        if (state.AttendedWeekIndices is { Count: > 0 })
        {
            int count = Math.Min(state.AttendedWeekIndices.Count, 20);
            for (int i = 0; i < count; i++)
                body[0x19C + i] = state.AttendedWeekIndices[i];
        }
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x1B4, 4), Math.Max(0, state.DungeonClearCount));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x1BC, 4), Math.Max(0, state.BonusUsedCount));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x1C0, 4), state.AttendedThisWeek ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x1C4, 4), state.WeeklyClaimedBitmap);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x1C8, 4), Math.Clamp(state.CurrentWeek, 1, 7));
        body[0x1CC] = state.CanAttend ? (byte)1 : (byte)0;
        body[0x1CD] = state.CanBonusAttend ? (byte)1 : (byte)0;
        body[0x1CE] = state.CanClaimSpecialReward ? (byte)1 : (byte)0;
        return body;
    }

    // C2153 (slot 11, bs=8B, 无ACK, RVA 0x713ad0/0x71b730): 13B 头 + I32(action: 0切页签/2消红点) + I32(param) = 21B.
    public static Client110EventCenterRequest ReadEventCenter2153(ReadOnlySpan<byte> body)
    {
        var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(EventCenterCommandOpcode, body, EventCenterRequestBytes);
        if (trimmed.Length != EventCenterRequestBytes)
            throw new ProtocolException("110CN C2153 event center request must be 21 bytes");
        int action = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(13, 4));
        int param = BinaryPrimitives.ReadInt32LittleEndian(trimmed.Slice(17, 4));
        return new Client110EventCenterRequest(action, param);
    }

    // N2451 (slot 1, bs=8B, RVA 0x706330 -> 0x71b1e0):
    //   U16(tabType) + U8(list1Count) + list1Count*[U32 eventId + U8 redDotFlag] + U8(list2Count) + list2Count*[U32 eventId]
    public static byte[] EventCenterNotice2451(
        ushort tabType,
        IReadOnlyList<Client110EventCenterRedDot>? redDots = null,
        IReadOnlyList<uint>? readEventIds = null)
    {
        IReadOnlyList<Client110EventCenterRedDot> list1 = redDots ?? [];
        IReadOnlyList<uint> list2 = readEventIds ?? [];
        if (list1.Count > byte.MaxValue || list2.Count > byte.MaxValue)
            throw new ProtocolException("110CN N2451 event center list exceeds U8 count");
        ushort normalizedTab = tabType >= 4 ? (ushort)0 : tabType;
        var writer = new PacketWriter(4 + list1.Count * 5 + list2.Count * 4)
            .U16(normalizedTab)
            .U8((byte)list1.Count);
        for (int i = 0; i < list1.Count; i++)
            writer.U32(list1[i].EventId).U8(list1[i].Flag);
        writer.U8((byte)list2.Count);
        for (int i = 0; i < list2.Count; i++)
            writer.U32(list2[i]);
        return writer.Bytes();
    }

    // N2171 (slot 1, bs=8B, RVA 0x3fd1390, ENUM_NOTIPACKET_CHARACTER_FATIGUE_MILEAGE): 4B = U32(fatigueMileage).
    public static byte[] FatigueMileageNotice4(uint fatigueMileage)
        => new PacketWriter(FatigueMileageNoticeBytes).U32(fatigueMileage).Bytes();
}
