using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

/// <summary>供 Client110PacketCodec 接入的已知 C2S 逻辑长度与 13B 栈头规格。</summary>
public readonly record struct Client110C2SPaddingSpec(
    ushort Opcode,
    int LogicalLength,
    bool HasEmbedded13ByteHeader,
    string EnumName);

// -----------------------------------------------------------------------------
// C2S 请求模型
// -----------------------------------------------------------------------------

/// <summary>C2042 (0x7fa) ENUM_CMDPACKET_LEGION_START (17B: 13B pad + u32 legion_type)。</summary>
public sealed record Client110LegionStartRequest(uint LegionType);

/// <summary>C2043 (0x7fb) ENUM_CMDPACKET_LEGION_FAIL (17B: 13B pad + u32 reason)。</summary>
public sealed record Client110LegionFailRequest(uint Reason);

/// <summary>C2044 (0x7fc) ENUM_CMDPACKET_LEGION_ENTER_DUNGEON (21B: 13B pad + u32 legion_type + i32 phase_index)。</summary>
public sealed record Client110LegionEnterDungeonRequest(uint LegionType, int PhaseIndex);

/// <summary>C2045 (0x7fd) ENUM_CMDPACKET_LEGION_REWARD_END (22B: 13B pad + u32 legion_type + i32 phase_index + u8 boss_id)。</summary>
public sealed record Client110LegionRewardEndRequest(uint LegionType, int PhaseIndex, byte BossId);

/// <summary>C2046 (0x7fe) / C2079 (0x81f) 军团作战/难度选择请求 (19B: 13B pad + u32 action + i16 oper_index)。</summary>
public sealed record Client110LegionOperationSelectRequest(uint Action, short OperIndex);

/// <summary>C1645 (0x66d) ENUM_CMDPACKET_PARTY_MOVIE_SKIP (1B: u8 skip_flag，无 13B 栈头)。</summary>
public sealed record Client110PartyMovieSkipRequest(byte SkipFlag);

// -----------------------------------------------------------------------------
// S2C 通知子结构模型
// -----------------------------------------------------------------------------

/// <summary>ST_LEGION_REWARD_ITEM (精确 40B / 0x28)，用于 N2260 / N2261 / N2324。</summary>
public sealed record Client110LegionRewardItem(
    uint ItemId,
    uint ItemCount,
    uint Field08 = 0,
    ushort Field0C = 0,
    ImmutableArray<byte> CustomOptionData = default,
    byte Pad23 = 0,
    ushort Field24 = 0,
    ushort Pad26 = 0)
{
    public static Client110LegionRewardItem Empty { get; } = new(0, 0);
}

/// <summary>ST_LEGION_ENTRY_SLOT (精确 20B)，用于 N2262 三个军团槽位（0=伊斯大陆, 1=次元回廊, 2=幽暗岛）。</summary>
public sealed record Client110LegionEntrySlot(
    ushort WeeklyEntryUsed = 0,
    ushort Phase0RewardUsed = 0,
    ushort Phase1RewardUsed = 0,
    ushort Phase2RewardUsed = 0,
    ushort Phase3RewardUsed = 0,
    ushort Pad0A = 0,
    uint Reserved0C = 0,
    byte Reserved10 = 0)
{
    public static Client110LegionEntrySlot Empty { get; } = new();
}

/// <summary>ST_ISPINS_DRAGON_SLOT / ST_CLOISTER_BOSS_SLOT (精确 8B: i32 id + i32 state)。</summary>
public sealed record Client110LegionBossSlot(int BossId = -1, int StateOrParam = -1)
{
    public static Client110LegionBossSlot Empty { get; } = new(-1, -1);
}

/// <summary>ST_ISPINS_OPER_CARD (精确 8B)，用于 N2263[3]。</summary>
public sealed record Client110IspinsOperCard(
    short OperIndex = -1,
    short OperParam = 0,
    ushort Field04 = 0,
    byte Field06 = 0,
    byte Pad07 = 0)
{
    public static Client110IspinsOperCard Empty { get; } = new();
}

/// <summary>ST_CLOISTER_OPER_SLOT (精确 10B)，用于 N2322[4]（第 4 档为超越难度）。</summary>
public sealed record Client110CloisterOperSlot(
    short OperIndex = -1,
    short OperParam = 0,
    ushort Field04 = 0,
    byte Field06 = 0,
    byte Field07 = 0,
    byte TranscendenceOrState = 0,
    byte Pad09 = 0)
{
    public static Client110CloisterOperSlot Empty { get; } = new();
}

/// <summary>
/// ST_PRE_BAKAL_CELL (精确 4B)，用于 N2290 7x7 迷宫（行主序 y*7+x）。
/// DNF.exe 0xe1cb18..0xe1cc43 原生语义：
/// - byte[0] (RoomState): 房间已清除标记（0=未清除/存活，1=已清除；对三龙格 0=龙存活注册 map[(3,dragonId)]，1=龙已死）；
/// - byte[1] (MonsterOrBuffType): 守门将 Named ID (1..3，非龙格有效)；
/// - byte[2] (IsClearedOrVisited): 巡逻精英 Brute ID (1..3，非龙格有效)；
/// - byte[3] (SpecialFlag): 隐藏目标 Hidden Object ID (1..3，非龙格有效)。
/// 注意：非龙域格（如大本营 S=(0,3) 或走廊 x）严禁同时非零设置 byte[2] 与 byte[3]，否则客户端 0xe296ea 龙域索引 -1 越界崩溃。
/// </summary>
public sealed record Client110PreBakalCell(
    byte RoomState = 0,
    byte MonsterOrBuffType = 0,
    byte IsClearedOrVisited = 0,
    byte SpecialFlag = 0)
{
    public static Client110PreBakalCell Empty { get; } = new();
}

/// <summary>ST_PRE_BAKAL_DRAGON (精确 10B)，用于 N2290 三龙状态。</summary>
public sealed record Client110PreBakalDragonState(
    byte DragonId,
    byte DragonState,
    uint CurrentValue,
    uint MaxValue);

/// <summary>ST_PRE_BAKAL_REWARD_ITEM (精确 29B: u32 id + u32 count + bytes[21] customOption)，用于 N2292。</summary>
public sealed record Client110PreBakalRewardItem(
    uint ItemId,
    uint ItemCount,
    ImmutableArray<byte> CustomOptionData = default);

/// <summary>ST_PRE_BAKAL_MEMBER_REWARD，用于 N2292 单名队员（固定 6 个分类槽）。</summary>
public sealed record Client110PreBakalMemberReward(
    byte MemberSlotIndex,
    byte NoRewardFlag,
    IReadOnlyList<IReadOnlyList<Client110PreBakalRewardItem>?>? Categories = null);

/// <summary>
/// 110CN 军团（失落之地：伊斯大陆 81、大魔法师的次元回廊 84）与机械崛起：开战（82）协议编解码器。
/// 全部字节偏移严格遵循 `spec-m0-legion-prebakal.json`（DNF.exe ImageBase=0x140000000 静态反汇编实证）：
/// - C2042(17B)/C2043(17B)/C2044(21B)/C2045(22B)/C2046(19B)/C2079(19B) 跳过前 13B 未初始化栈头，从 +0x0d 起读并容忍 AES 零填充尾；
/// - C2058(0B)/C2064(0B)/C1645(1B) 无 13B 栈头；
/// - N2260(1772B)/N2261(1605B)/N2262(84B)/N2263(79B)/N2264(3B)/N2322(107B)/N2323(3B)/N2324(805B)/N2290(256B)/N2291(12B)/N2292(变长)；
/// - ACK payload 严格按规范长度（ACK2042=4B, ACK2043=8B, ACK2044=12B, ACK2045=13B, ACK2046=19B, ACK2079=19B, ACK2064成功=0B/失败=20B），
///   同时提供 <see cref="WrapClass1AckSuccess"/> / <see cref="WrapClass1AckFailure"/> 封装客户端 Class 1 外层分发头（U8(1) / U8(0)+U16(err)）。
/// </summary>
public static class Client110LegionPreBakalPackets
{
    // -------------------------------------------------------------------------
    // Opcodes
    // -------------------------------------------------------------------------

    public const ushort PartyMovieSkipOpcode = 1645;                     // 0x66d
    public const ushort PartyMovieSkipNoticeOpcode = 1660;               // 0x67c ENUM_NOTIPACKET_PARTY_MOVIE_SKIP (0B 空体, DNF.exe 0x39a8f70->0x37d9b50 关闭0x642全屏电影窗)
    public const ushort LegionStartOpcode = 2042;                        // 0x7fa
    public const ushort LegionFailOpcode = 2043;                         // 0x7fb
    public const ushort LegionEnterDungeonOpcode = 2044;                 // 0x7fc
    public const ushort LegionRewardEndOpcode = 2045;                    // 0x7fd
    public const ushort IspinsOperationSelectOpcode = 2046;              // 0x7fe
    public const ushort IspinsOperationClearOpcode = 2047;               // 0x7ff (enum only)
    public const ushort PlayerRevivePhaseChangeOpcode = 2058;            // 0x80a
    public const ushort PreBakalStartOpcode = 2064;                      // 0x810
    public const ushort DimensionCloisterOperationSelectOpcode = 2079;   // 0x81f
    public const ushort DimensionCloisterOperationClearOpcode = 2080;    // 0x820 (enum only)
    public const ushort DuskyIslandOperationSelectOpcode = 2142;         // 0x85e

    public const ushort EventInfoNoticeOpcode = 108;                     // 0x6c
    public const ushort DungeonEntryCountNoticeOpcode = 537;             // 0x219 (6B: U32 dungeonId + U8 dailyRem + U8 weeklyRem -> g_DungeonMgr+0xfee8)
    public const ushort RaidClearCountNoticeOpcode = 1434;               // 0x59a (0x14399cb40 -> 0x1439a5590 -> g_RaidMgr+0x380)
    public const ushort LegionTimerNoticeOpcode = 1474;                  // 0x5c2 (0x143fb6ef0 -> 0x14184dd40 -> g_LegionTimerMgr+0x128/+0x130)
    public const ushort LegionBasicClearRewardNoticeOpcode = 2260;       // 0x8d4
    public const ushort LegionAdditionalClearRewardNoticeOpcode = 2261;  // 0x8d5
    public const ushort LegionEntryCharacInfoNoticeOpcode = 2262;        // 0x8d6
    public const ushort IspinsInfoNoticeOpcode = 2263;                   // 0x8d7
    public const ushort IspinsOperationNoticeOpcode = 2264;              // 0x8d8
    public const ushort PreBakalInfoNoticeOpcode = 2290;                 // 0x8f2
    public const ushort PreBakalLocalGaugeNoticeOpcode = 2291;           // 0x8f3
    public const ushort PreBakalClearRewardNoticeOpcode = 2292;          // 0x8f4
    public const ushort DimensionCloisterInfoNoticeOpcode = 2322;        // 0x912
    public const ushort DimensionCloisterOperationNoticeOpcode = 2323;   // 0x913
    public const ushort DimensionCloisterOperationRewardNoticeOpcode = 2324; // 0x914
    public const ushort DuskyIslandInfoNoticeOpcode = 2468;              // 0x9a4
    public const ushort DuskyIslandOperationNoticeOpcode = 2469;         // 0x9a5

    // -------------------------------------------------------------------------
    // Exact Byte Length Constants
    // -------------------------------------------------------------------------

    public const int EmbeddedHeaderBytes = 13;
    public const int MaxCipherPaddingBytes = 15; // 110CN cipher block sizes are <= 16B
    public const int CustomOptionBytes = 21;

    public const int C2042Bytes = 17;
    public const int C2043Bytes = 17;
    public const int C2044Bytes = 21;
    public const int C2045Bytes = 22;
    public const int C2046Bytes = 19;
    public const int C2079Bytes = 19;
    public const int C2142Bytes = 19;
    public const int C2058Bytes = 0;
    public const int C2064Bytes = 0;
    public const int C1645Bytes = 1;

    public const int Ack2042Bytes = 4;
    public const int Ack2043Bytes = 8;
    public const int Ack2044Bytes = 12;
    public const int Ack2045Bytes = 13;
    public const int Ack2046Bytes = 19;
    public const int Ack2079Bytes = 19;
    public const int Ack2142Bytes = 19;
    public const int Ack2064SuccessBytes = 0;
    public const int Ack2064FailureBytes = 20;

    public const int RewardItemBytes = 40;       // ST_LEGION_REWARD_ITEM (0x28)
    public const int EntrySlotBytes = 20;        // ST_LEGION_ENTRY_SLOT
    public const int Notice2260Bytes = 1772;     // 0x6ec
    public const int Notice2261Bytes = 1605;     // 0x645
    public const int Notice2262Bytes = 84;       // 0x54
    public const int Notice2263Bytes = 79;       // 0x4f
    public const int Notice2264Bytes = 3;
    public const int Notice2322Bytes = 107;      // 0x6b
    public const int Notice2323Bytes = 3;
    public const int Notice2324Bytes = 805;      // 0x325
    public const int Notice2468Bytes = 121;      // 0x79
    public const int Notice2469Bytes = 3;
    public const int Notice2290Bytes = 256;      // 0x100
    public const int Notice2291Bytes = 12;       // 0x0c
    public const int Notice1434SingleRaidBytes = 28; // 1 + (1 + 12 + 1) + (1 + 12)
    public const int Notice1474Bytes = 8;            // u32 durationSec + u32 startUnix
    public const uint DefaultLegionTimerDurationSeconds = 3600u; // 原版军团本 60 分钟时限
    public const int PreBakalRewardItemBytes = 29;
    public const int PreBakalRewardCategoryCount = 6;

    // -------------------------------------------------------------------------
    // Exported Coordinator Tables
    // -------------------------------------------------------------------------

    /// <summary>五大特殊频道（81 伊斯大陆 / 82 开战 / 83 巴卡尔 / 84 次元回廊 / 91 幽暗岛）必须通过 N108 下发的开放活动 ID。</summary>
    public static readonly ushort[] OpenEventIds = [776, 640, 641, 621, 642];

    /// <summary>供 <see cref="Client110PacketCodec.TrimKnownC2SPadding"/> 接线的全部 C2S 逻辑长度规格表。</summary>
    public static readonly Client110C2SPaddingSpec[] KnownC2SPaddingSpecs =
    [
        new(LegionStartOpcode, C2042Bytes, true, "ENUM_CMDPACKET_LEGION_START"),
        new(LegionFailOpcode, C2043Bytes, true, "ENUM_CMDPACKET_LEGION_FAIL"),
        new(LegionEnterDungeonOpcode, C2044Bytes, true, "ENUM_CMDPACKET_LEGION_ENTER_DUNGEON"),
        new(LegionRewardEndOpcode, C2045Bytes, true, "ENUM_CMDPACKET_LEGION_REWARD_END"),
        new(IspinsOperationSelectOpcode, C2046Bytes, true, "ENUM_CMDPACKET_STOLEN_LAND_ISPINS_OPERATION_SELECT"),
        new(DimensionCloisterOperationSelectOpcode, C2079Bytes, true, "ENUM_CMDPACKET_MYRES_DIMENSION_CLOISTER_OPERATION_SELECT"),
        new(DuskyIslandOperationSelectOpcode, C2142Bytes, true, "ENUM_CMDPACKET_DUSKY_ISLAND_OPERATION_SELECT"),
        new(PartyMovieSkipOpcode, C1645Bytes, false, "ENUM_CMDPACKET_PARTY_MOVIE_SKIP")
    ];

    /// <summary>查询 C2S opcode 的逻辑长度（可用于 Client110PacketCodec 块填充裁剪）。</summary>
    public static int? TryKnownC2SLength(ushort opcode, ReadOnlySpan<byte> decryptedBody)
    {
        int? expected = opcode switch
        {
            LegionStartOpcode => C2042Bytes,
            LegionFailOpcode => C2043Bytes,
            LegionEnterDungeonOpcode => C2044Bytes,
            LegionRewardEndOpcode => C2045Bytes,
            IspinsOperationSelectOpcode => C2046Bytes,
            DimensionCloisterOperationSelectOpcode => C2079Bytes,
            DuskyIslandOperationSelectOpcode => C2142Bytes,
            PartyMovieSkipOpcode => C1645Bytes,
            _ => null
        };
        return expected is int len && decryptedBody.Length >= len ? len : null;
    }

    // -------------------------------------------------------------------------
    // C2S Decoders
    // -------------------------------------------------------------------------

    /// <summary>解码 C2042 (17B: 跳过 13B 栈头，+0x0d u32 legion_type)。</summary>
    public static Client110LegionStartRequest ReadC2042(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2042Bytes, "C2042 LEGION_START");
        uint legionType = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        return new Client110LegionStartRequest(legionType);
    }

    /// <summary>解码 C2043 (17B: 跳过 13B 栈头，+0x0d u32 reason)。</summary>
    public static Client110LegionFailRequest ReadC2043(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2043Bytes, "C2043 LEGION_FAIL");
        uint reason = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        return new Client110LegionFailRequest(reason);
    }

    /// <summary>解码 C2044 (21B: 跳过 13B 栈头，+0x0d u32 legion_type, +0x11 i32 phase_index)。</summary>
    public static Client110LegionEnterDungeonRequest ReadC2044(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2044Bytes, "C2044 LEGION_ENTER_DUNGEON");
        uint legionType = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        int phaseIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4));
        return new Client110LegionEnterDungeonRequest(legionType, phaseIndex);
    }

    /// <summary>解码 C2045 (22B: 跳过 13B 栈头，+0x0d u32 legion_type, +0x11 i32 phase_index, +0x15 u8 boss_id)。</summary>
    public static Client110LegionRewardEndRequest ReadC2045(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2045Bytes, "C2045 LEGION_REWARD_END");
        uint legionType = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        int phaseIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4));
        byte bossId = payload[8];
        return new Client110LegionRewardEndRequest(legionType, phaseIndex, bossId);
    }

    /// <summary>解码 C2046 (19B: 跳过 13B 栈头，+0x0d u32 action, +0x11 i16 oper_index)。</summary>
    public static Client110LegionOperationSelectRequest ReadC2046(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2046Bytes, "C2046 ISPINS_OPERATION_SELECT");
        uint action = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        short operIndex = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(4, 2));
        return new Client110LegionOperationSelectRequest(action, operIndex);
    }

    /// <summary>解码 C2079 (19B: 跳过 13B 栈头，+0x0d u32 action, +0x11 i16 oper_index)。</summary>
    public static Client110LegionOperationSelectRequest ReadC2079(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2079Bytes, "C2079 CLOISTER_OPERATION_SELECT");
        uint action = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        short operIndex = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(4, 2));
        return new Client110LegionOperationSelectRequest(action, operIndex);
    }

    /// <summary>解码 C2142 (19B: 跳过 13B 栈头，+0x0d u32 action, +0x11 i16 oper_index，与 DNF.exe 0xAD7D3E 一致)。</summary>
    public static Client110LegionOperationSelectRequest ReadC2142(ReadOnlySpan<byte> body)
    {
        var payload = SliceAfter13ByteHeader(body, C2142Bytes, "C2142 DUSKY_ISLAND_OPERATION_SELECT");
        uint action = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
        short operIndex = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(4, 2));
        return new Client110LegionOperationSelectRequest(action, operIndex);
    }

    /// <summary>解码 C2058 (0B 空包，无 13B 栈头)。</summary>
    public static void ReadC2058(ReadOnlySpan<byte> body)
        => ValidateZeroTrailingPadding(body, 0, "C2058 PLAYER_REVIVE_WHEN_PHASE_CHANGE");

    /// <summary>解码 C2064 (0B 空包，无 13B 栈头)。</summary>
    public static void ReadC2064(ReadOnlySpan<byte> body)
        => ValidateZeroTrailingPadding(body, 0, "C2064 PRE_BAKAL_START");

    /// <summary>解码 C1645 (1B u8 skip_flag，无 13B 栈头)。</summary>
    public static Client110PartyMovieSkipRequest ReadC1645(ReadOnlySpan<byte> body)
    {
        if (body.Length < C1645Bytes)
            throw new ProtocolException("110CN C1645 PARTY_MOVIE_SKIP requires at least 1 byte");
        ValidateZeroTrailingPadding(body, C1645Bytes, "C1645 PARTY_MOVIE_SKIP");
        return new Client110PartyMovieSkipRequest(body[0]);
    }

    // -------------------------------------------------------------------------
    // Class 1 ACK Outer Framing Helpers
    // (DNF.exe Class 1 dispatcher reads U8(dl_flag) and on 0 reads U16(r8w) before invoking ACK handler)
    // -------------------------------------------------------------------------

    /// <summary>封装 110CN Class 1 ACK 成功线包体：U8(1) + handlerPayload。</summary>
    public static byte[] WrapClass1AckSuccess(ReadOnlySpan<byte> handlerPayload)
        => new PacketWriter(1 + handlerPayload.Length).U8(1).Raw(handlerPayload).Bytes();

    /// <summary>封装 110CN Class 1 ACK 失败线包体：U8(0) + U16(dispatchError) + extraFailurePayload。</summary>
    public static byte[] WrapClass1AckFailure(ushort dispatchError, ReadOnlySpan<byte> extraFailurePayload = default)
        => new PacketWriter(3 + extraFailurePayload.Length).U8(0).U16(dispatchError).Raw(extraFailurePayload).Bytes();

    // -------------------------------------------------------------------------
    // Shared Legion ACK Encoders (Handler Payload Exact Lengths per spec)
    // -------------------------------------------------------------------------

    /// <summary>ACK 2042 handler payload (精确 4B: u32 error_code)。</summary>
    public static byte[] Ack2042(uint errorCode = 0)
        => new PacketWriter(Ack2042Bytes)
            .U32(errorCode)
            .Bytes();

    /// <summary>ACK 2043 handler payload (精确 8B: u32 result + i32 param)。</summary>
    public static byte[] Ack2043(uint result = 0, int param = -1)
        => new PacketWriter(Ack2043Bytes)
            .U32(result)
            .I32(param)
            .Bytes();

    /// <summary>ACK 2044 handler payload (精确 12B: u32 result + u32 legion_type + i32 phase_index)。</summary>
    public static byte[] Ack2044(uint result = 0, uint legionType = 104, int phaseIndex = -1)
        => new PacketWriter(Ack2044Bytes)
            .U32(result)
            .U32(legionType)
            .I32(phaseIndex)
            .Bytes();

    /// <summary>ACK 2045 handler payload (精确 13B: u32 result + u32 legion_type + i32 phase_index + u8 boss_id)。</summary>
    public static byte[] Ack2045(uint result = 0, uint legionType = 104, int phaseIndex = -1, byte bossId = 255)
        => new PacketWriter(Ack2045Bytes)
            .U32(result)
            .U32(legionType)
            .I32(phaseIndex)
            .U8(bossId)
            .Bytes();

    // -------------------------------------------------------------------------
    // Ispins & Dimension Cloister Exclusive ACK Encoders (Exact 19B)
    // -------------------------------------------------------------------------

    /// <summary>ACK 2046 handler payload (精确 19B)。</summary>
    public static byte[] Ack2046(
        uint action = 0,
        short selectedOperIndex = -1,
        byte isLocked = 0,
        uint field07 = 0,
        uint uiTimerOrCount = 0,
        byte field0F = 0,
        byte pad10 = 0,
        ushort field11 = 0)
        => BuildOperationSelectAck19(action, selectedOperIndex, isLocked, field07, uiTimerOrCount, field0F, pad10, field11);

    /// <summary>ACK 2079 handler payload (精确 19B，与 ACK 2046 同构)。</summary>
    public static byte[] Ack2079(
        uint action = 0,
        short selectedOperIndex = -1,
        byte isLocked = 0,
        uint field07 = 0,
        uint uiTimerOrCount = 0,
        byte field0F = 0,
        byte pad10 = 0,
        ushort field11 = 0)
        => BuildOperationSelectAck19(action, selectedOperIndex, isLocked, field07, uiTimerOrCount, field0F, pad10, field11);

    /// <summary>ACK 2142 (0x85E) 幽暗岛难度选择应答 (精确 19B，与 DNF.exe 0xAD7A10 同构)。</summary>
    public static byte[] Ack2142(
        uint action = 0,
        short selectedOperIndex = -1,
        byte isLocked = 0,
        uint field07 = 0,
        uint uiTimerOrCount = 0,
        byte field0F = 0,
        byte pad10 = 0,
        ushort field11 = 0)
        => BuildOperationSelectAck19(action, selectedOperIndex, isLocked, field07, uiTimerOrCount, field0F, pad10, field11);

    private static byte[] BuildOperationSelectAck19(
        uint action,
        short selectedOperIndex,
        byte isLocked,
        uint field07,
        uint uiTimerOrCount,
        byte field0F,
        byte pad10,
        ushort field11)
        => new PacketWriter(Ack2046Bytes)
            .U32(action)                                // +0x00 (4B)
            .U16(unchecked((ushort)selectedOperIndex))  // +0x04 (2B i16)
            .U8(isLocked)                               // +0x06 (1B)
            .U32(field07)                               // +0x07 (4B)
            .U32(uiTimerOrCount)                        // +0x0b (4B)
            .U8(field0F)                                // +0x0f (1B)
            .U8(pad10)                                  // +0x10 (1B)
            .U16(field11)                               // +0x11 (2B)
            .Bytes();

    // -------------------------------------------------------------------------
    // Machine Revolution: Pre-Bakal ACK 2064 (Success = 0B, Failure = 20B)
    // -------------------------------------------------------------------------

    /// <summary>ACK 2064 成功 handler payload (精确 0B 空包；dl != 0 时客户端直接返回不读包体)。</summary>
    public static byte[] Ack2064Success() => [];

    /// <summary>ACK 2064 失败 handler payload (精确 20B: u32 errCode + u32[4] memberErrors；仅 dl == 0 时读取)。</summary>
    public static byte[] Ack2064Failure(uint errCode, uint[]? memberErrors = null)
    {
        if (memberErrors is not null && memberErrors.Length > 4)
            throw new ProtocolException("110CN ACK 2064 memberErrors supports at most 4 party members");

        var writer = new PacketWriter(Ack2064FailureBytes).U32(errCode);
        for (int i = 0; i < 4; i++)
            writer.U32(memberErrors is not null && i < memberErrors.Length ? memberErrors[i] : 0u);
        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // Shared Legion S2C Notices (N2260 / N2261 / N2262)
    // -------------------------------------------------------------------------

    /// <summary>
    /// DNF.exe 0x1411c2be2 (位掩码 0x443) 实证的 N2260 4 个独立展示槽位索引。
    /// 其余槽位 {2,3,4,5,7,8,9} 会被客户端合并为同一材料加成槽（覆写 itemId 并累加数量），严禁写入不同道具。
    /// </summary>
    public static readonly int[] BasicIndependentSlotIndices = [0, 1, 6, 10];

    /// <summary>
    /// N2260 (0x8d4) ENUM_NOTIPACKET_LEGION_BASIC_CLEAR_REWARD (精确 1772B / 0x6ec)。
    /// Layout: ST_LEGION_REWARD_ITEM[4][11] (1760B) + u64 clear_time_ms (8B) + u8[4] no_reward_flag (4B)。
    /// 注意：仅槽位 {0,1,6,10} 独立显示；槽位 {2,3,4,5,7,8,9} 会被客户端合并累加。
    /// </summary>
    public static byte[] Notice2260(
        IReadOnlyList<IReadOnlyList<Client110LegionRewardItem>?>? memberBasicRewards,
        ulong clearTimeMs,
        ReadOnlySpan<byte> noRewardFlags = default)
    {
        var writer = new PacketWriter(Notice2260Bytes);
        WriteRewardMatrix(writer, memberBasicRewards, memberCount: 4, slotsPerMember: 11);
        writer.U64(clearTimeMs);
        WriteFixedBytes4(writer, noRewardFlags);
        return writer.Bytes();
    }

    /// <summary>
    /// N2261 (0x8d5) ENUM_NOTIPACKET_LEGION_ADDITIONAL_CLEAR_REWARD (精确 1605B / 0x645)。
    /// Layout: u8 has_additional_reward (1B) + ST_LEGION_REWARD_ITEM[4][10] (1600B) + u8[4] no_reward_flag (4B)。
    /// </summary>
    public static byte[] Notice2261(
        bool hasAdditionalReward,
        IReadOnlyList<IReadOnlyList<Client110LegionRewardItem>?>? memberAdditionalRewards,
        ReadOnlySpan<byte> noRewardFlags = default)
    {
        var writer = new PacketWriter(Notice2261Bytes);
        writer.U8(hasAdditionalReward ? (byte)1 : (byte)0);
        WriteRewardMatrix(writer, memberAdditionalRewards, memberCount: 4, slotsPerMember: 10);
        WriteFixedBytes4(writer, noRewardFlags);
        return writer.Bytes();
    }

    /// <summary>
    /// N2262 (0x8d6) ENUM_NOTIPACKET_LEGION_ENTRY_CHARAC_INFO (精确 84B / 0x54)。
    /// Layout: ST_LEGION_ENTRY_SLOT[3] (60B) + i16[3][4] weekly_boss_order (24B)。
    /// </summary>
    public static byte[] Notice2262(
        IReadOnlyList<Client110LegionEntrySlot?>? entrySlots = null,
        IReadOnlyList<IReadOnlyList<short>?>? weeklyBossOrder = null)
    {
        var writer = new PacketWriter(Notice2262Bytes);

        // +0x00..+0x3b: ST_LEGION_ENTRY_SLOT[3] (3 * 20B = 60B)
        for (int i = 0; i < 3; i++)
        {
            var slot = entrySlots is not null && i < entrySlots.Count && entrySlots[i] is not null
                ? entrySlots[i]!
                : Client110LegionEntrySlot.Empty;
            writer
                .U16(slot.WeeklyEntryUsed)   // +0x00 (2B)
                .U16(slot.Phase0RewardUsed)  // +0x02 (2B)
                .U16(slot.Phase1RewardUsed)  // +0x04 (2B)
                .U16(slot.Phase2RewardUsed)  // +0x06 (2B)
                .U16(slot.Phase3RewardUsed)  // +0x08 (2B)
                .U16(slot.Pad0A)             // +0x0a (2B)
                .U32(slot.Reserved0C)        // +0x0c (4B)
                .U8(slot.Reserved10)         // +0x10 (1B)
                .Raw([0, 0, 0]);             // +0x11..+0x13 pad_11 (3B)
        }

        // +0x3c..+0x53: i16[3][4] weekly_boss_order (24B, unused slots = -1)
        for (int row = 0; row < 3; row++)
        {
            var orderRow = weeklyBossOrder is not null && row < weeklyBossOrder.Count ? weeklyBossOrder[row] : null;
            for (int col = 0; col < 4; col++)
            {
                short bossId = orderRow is not null && col < orderRow.Count ? orderRow[col] : (short)-1;
                writer.U16(unchecked((ushort)bossId));
            }
        }

        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // Ispins Exclusive S2C Notices (N2263 / N2264)
    // -------------------------------------------------------------------------

    /// <summary>
    /// N2263 (0x8d7) ENUM_NOTIPACKET_STOLEN_LAND_ISPINS_INFO (精确 79B / 0x4f)。
    /// </summary>
    public static byte[] Notice2263(
        short usedRerollOrRetryCount = 0,
        sbyte activeOperSlot = -1,
        uint contentState = 0,
        uint subState = 0,
        int phaseIndex = 0,
        int field0F = -1,
        IReadOnlyList<Client110LegionBossSlot?>? dragonSlots = null,
        IReadOnlyList<Client110IspinsOperCard?>? operationCards = null,
        byte field4B = 0,
        byte pad4C = 0,
        ushort field4D = 0)
    {
        var writer = new PacketWriter(Notice2263Bytes)
            .U16(unchecked((ushort)usedRerollOrRetryCount)) // +0x00 (2B)
            .U8(unchecked((byte)activeOperSlot))            // +0x02 (1B i8)
            .U32(contentState)                              // +0x03 (4B: 0=IDLE可开始作战, 2=IN_PROGRESS, 5=FINISHED封场, 6=WAIT_OPER_SELECT待选牌, 7=NONE)
            .U32(subState)                                  // +0x07 (4B)
            .I32(phaseIndex)                                // +0x0b (4B)
            .I32(field0F);                                  // +0x0f (4B)

        // +0x13..+0x32: ST_ISPINS_DRAGON_SLOT[4] (32B)
        for (int i = 0; i < 4; i++)
        {
            var slot = dragonSlots is not null && i < dragonSlots.Count && dragonSlots[i] is not null
                ? dragonSlots[i]!
                : Client110LegionBossSlot.Empty;
            writer.I32(slot.BossId).I32(slot.StateOrParam);
        }

        // +0x33..+0x4a: ST_ISPINS_OPER_CARD[3] (24B)
        for (int i = 0; i < 3; i++)
        {
            var card = operationCards is not null && i < operationCards.Count && operationCards[i] is not null
                ? operationCards[i]!
                : Client110IspinsOperCard.Empty;
            writer
                .U16(unchecked((ushort)card.OperIndex))
                .U16(unchecked((ushort)card.OperParam))
                .U16(card.Field04)
                .U8(card.Field06)
                .U8(card.Pad07);
        }

        return writer
            .U8(field4B)    // +0x4b (1B)
            .U8(pad4C)      // +0x4c (1B)
            .U16(field4D)   // +0x4d (2B)
            .Bytes();
    }

    /// <summary>N2264 (0x8d8) ENUM_NOTIPACKET_STOLEN_LAND_ISPINS_OPERATION (精确 3B: i16 oper_index + u8 result)。</summary>
    public static byte[] Notice2264(short operIndex, byte result)
        => new PacketWriter(Notice2264Bytes)
            .U16(unchecked((ushort)operIndex))
            .U8(result)
            .Bytes();

    // -------------------------------------------------------------------------
    // Dimension Cloister Exclusive S2C Notices (N2322 / N2323 / N2324)
    // -------------------------------------------------------------------------

    /// <summary>
    /// N2322 (0x912) ENUM_NOTIPACKET_MYRES_DIMENSION_CLOISTER_INFO (精确 107B / 0x6b)。
    /// </summary>
    public static byte[] Notice2322(
        short usedRetryOrRerollCount = 0,
        sbyte activeOperSlot = -1,
        uint contentState = 0,
        uint subState = 0,
        int phaseIndex = 0,
        int field0F = -1,
        int field13 = -1,
        IReadOnlyList<Client110LegionBossSlot?>? bossSlots = null,
        IReadOnlyList<Client110CloisterOperSlot?>? operationDifficultySlots = null,
        byte field67 = 0,
        byte pad68 = 0,
        ushort field69 = 0)
    {
        var writer = new PacketWriter(Notice2322Bytes)
            .U16(unchecked((ushort)usedRetryOrRerollCount)) // +0x00 (2B)
            .U8(unchecked((byte)activeOperSlot))            // +0x02 (1B i8, 0..3 含超越难度)
            .U32(contentState)                              // +0x03 (4B)
            .U32(subState)                                  // +0x07 (4B)
            .I32(phaseIndex)                                // +0x0b (4B)
            .I32(field0F)                                   // +0x0f (4B)
            .I32(field13);                                  // +0x13 (4B)

        // +0x17..+0x3e: ST_CLOISTER_BOSS_SLOT[5] (40B)
        for (int i = 0; i < 5; i++)
        {
            var slot = bossSlots is not null && i < bossSlots.Count && bossSlots[i] is not null
                ? bossSlots[i]!
                : Client110LegionBossSlot.Empty;
            writer.I32(slot.BossId).I32(slot.StateOrParam);
        }

        // +0x3f..+0x66: ST_CLOISTER_OPER_SLOT[4] (4 * 10B = 40B)
        for (int i = 0; i < 4; i++)
        {
            var oper = operationDifficultySlots is not null && i < operationDifficultySlots.Count && operationDifficultySlots[i] is not null
                ? operationDifficultySlots[i]!
                : Client110CloisterOperSlot.Empty;
            writer
                .U16(unchecked((ushort)oper.OperIndex))
                .U16(unchecked((ushort)oper.OperParam))
                .U16(oper.Field04)
                .U8(oper.Field06)
                .U8(oper.Field07)
                .U8(oper.TranscendenceOrState)
                .U8(oper.Pad09);
        }

        return writer
            .U8(field67)    // +0x67 (1B)
            .U8(pad68)      // +0x68 (1B)
            .U16(field69)   // +0x69 (2B)
            .Bytes();
    }

    /// <summary>N2323 (0x913) ENUM_NOTIPACKET_MYRES_DIMENSION_CLOISTER_OPERATION (精确 3B: i16 oper_index + u8 result)。</summary>
    public static byte[] Notice2323(short operIndex, byte result)
        => new PacketWriter(Notice2323Bytes)
            .U16(unchecked((ushort)operIndex))
            .U8(result)
            .Bytes();

    /// <summary>
    /// N2324 (0x914) ENUM_NOTIPACKET_MYRES_DIMENSION_OPERATION_REWARD (精确 805B / 0x325)。
    /// Layout: u8 has_reward (1B) + ST_LEGION_REWARD_ITEM[4][5] (800B) + u8[4] no_reward_flag (4B)。
    /// </summary>
    public static byte[] Notice2324(
        bool hasReward,
        IReadOnlyList<IReadOnlyList<Client110LegionRewardItem>?>? memberOperationRewards,
        ReadOnlySpan<byte> noRewardFlags = default)
    {
        var writer = new PacketWriter(Notice2324Bytes);
        writer.U8(hasReward ? (byte)1 : (byte)0);
        WriteRewardMatrix(writer, memberOperationRewards, memberCount: 4, slotsPerMember: 5);
        WriteFixedBytes4(writer, noRewardFlags);
        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // Dusky Island Exclusive S2C Notices (N2468 / N2469, verified @ 0xAD7BB0 / 0xAD7C40)
    // -------------------------------------------------------------------------

    /// <summary>
    /// N2468 (0x9a4) 幽暗岛状态同步 (精确 121B / 0x79，与 DNF.exe 0xACCCD0 / 0xACF920 逐字节一致)：
    /// +0x00 i16 selectedOper, +0x02 i8 activeFlag, +0x03 u32 contentState, +0x07 u32 subState,
    /// +0x0b i32 phaseIndex, +0x0f i32 field0F, +0x13 i32 field13,
    /// +0x17 ST_LEGION_BOSS_SLOT[3] (24B), +0x2f ST_OPER_SLOT[3] (30B), +0x4d ST_OPER_SLOT[4] (40B), +0x75 tail (4B)。
    /// </summary>
    public static byte[] Notice2468(
        short selectedOperOrRetry = -1,
        sbyte activeOperSlot = -1,
        uint contentState = 0,
        uint subState = 0,
        int phaseIndex = 0,
        int field0F = -1,
        int field13 = -1,
        IReadOnlyList<Client110LegionBossSlot?>? bossSlots = null,
        IReadOnlyList<Client110CloisterOperSlot?>? stageSlots = null,
        IReadOnlyList<Client110CloisterOperSlot?>? operationDifficultySlots = null,
        byte field75 = 0,
        byte pad76 = 0,
        ushort field77 = 0)
    {
        var writer = new PacketWriter(Notice2468Bytes)
            .U16(unchecked((ushort)selectedOperOrRetry)) // +0x00 (2B)
            .U8(unchecked((byte)activeOperSlot))         // +0x02 (1B)
            .U32(contentState)                           // +0x03 (4B: 0=IDLE, 2=IN_PROGRESS, 5=FINISHED, 6=WAIT_OPER_SELECT)
            .U32(subState)                               // +0x07 (4B)
            .I32(phaseIndex)                             // +0x0b (4B)
            .I32(field0F)                                // +0x0f (4B)
            .I32(field13);                               // +0x13 (4B)

        // +0x17..+0x2e: 3 boss slots (24B)
        for (int i = 0; i < 3; i++)
        {
            var slot = bossSlots is not null && i < bossSlots.Count && bossSlots[i] is not null
                ? bossSlots[i]!
                : Client110LegionBossSlot.Empty;
            writer.I32(slot.BossId).I32(slot.StateOrParam);
        }

        // +0x2f..+0x4c: 3 stage oper slots (30B)
        for (int i = 0; i < 3; i++)
        {
            var oper = stageSlots is not null && i < stageSlots.Count && stageSlots[i] is not null
                ? stageSlots[i]!
                : Client110CloisterOperSlot.Empty;
            writer
                .U16(unchecked((ushort)oper.OperIndex))
                .U16(unchecked((ushort)oper.OperParam))
                .U16(oper.Field04)
                .U8(oper.Field06)
                .U8(oper.Field07)
                .U8(oper.TranscendenceOrState)
                .U8(oper.Pad09);
        }

        // +0x4d..+0x74: 4 difficulty oper slots (40B)
        for (int i = 0; i < 4; i++)
        {
            var oper = operationDifficultySlots is not null && i < operationDifficultySlots.Count && operationDifficultySlots[i] is not null
                ? operationDifficultySlots[i]!
                : Client110CloisterOperSlot.Empty;
            writer
                .U16(unchecked((ushort)oper.OperIndex))
                .U16(unchecked((ushort)oper.OperParam))
                .U16(oper.Field04)
                .U8(oper.Field06)
                .U8(oper.Field07)
                .U8(oper.TranscendenceOrState)
                .U8(oper.Pad09);
        }

        return writer
            .U8(field75)    // +0x75 (1B)
            .U8(pad76)      // +0x76 (1B)
            .U16(field77)   // +0x77 (2B)
            .Bytes();
    }

    /// <summary>N2469 (0x9a5) 幽暗岛阶段/难度确认通知 (精确 3B: i16 oper_index + u8 result，与 DNF.exe 0xAD7C40 一致)。</summary>
    public static byte[] Notice2469(short operIndex, byte result)
        => new PacketWriter(Notice2469Bytes)
            .U16(unchecked((ushort)operIndex))
            .U8(result)
            .Bytes();

    // -------------------------------------------------------------------------
    // Machine Revolution: Pre-Bakal S2C Notices (N2290 / N2291 / N2292)
    // -------------------------------------------------------------------------

    /// <summary>
    /// N2290 (0x8f2) ENUM_NOTIPACKET_PRE_BAKAL_INFO (精确 256B / 0x100)。
    /// Layout: 16B header + ST_PRE_BAKAL_CELL[7][7] (196B) + ST_PRE_BAKAL_DRAGON[3] (30B) + 14B tail。
    /// </summary>
    public static byte[] Notice2290(
        uint state,
        uint subStateOrFlag,
        uint remainTimeSec,
        uint moraleOrBuffGauge,
        IReadOnlyList<Client110PreBakalCell?>? mazeGrid49 = null,
        IReadOnlyList<Client110PreBakalDragonState?>? threeDragons = null,
        byte fieldF2 = 0,
        byte fieldF3 = 0,
        uint fieldF4 = 0,
        uint reenterCooldownEndTime = 0,
        ReadOnlySpan<byte> dragonExtraFlags3 = default,
        byte fieldFF = 0)
    {
        var writer = new PacketWriter(Notice2290Bytes)
            .U32(state)              // +0x00 (4B: 2 = 进行中)
            .U32(subStateOrFlag)     // +0x04 (4B)
            .U32(remainTimeSec)      // +0x08 (4B)
            .U32(moraleOrBuffGauge); // +0x0c (4B)

        // +0x10..+0xd3: ST_PRE_BAKAL_CELL[7][7] (49 * 4B = 196B)
        for (int i = 0; i < 49; i++)
        {
            var cell = mazeGrid49 is not null && i < mazeGrid49.Count && mazeGrid49[i] is not null
                ? mazeGrid49[i]!
                : Client110PreBakalCell.Empty;
            writer
                .U8(cell.RoomState)
                .U8(cell.MonsterOrBuffType)
                .U8(cell.IsClearedOrVisited)
                .U8(cell.SpecialFlag);
        }

        // +0xd4..+0xf1: ST_PRE_BAKAL_DRAGON[3] (3 * 10B = 30B，原生 DragonId 为 1..3)
        for (int i = 0; i < 3; i++)
        {
            var dragon = threeDragons is not null && i < threeDragons.Count && threeDragons[i] is not null
                ? threeDragons[i]!
                : new Client110PreBakalDragonState((byte)(i + 1), 0, 10000, 10000);
            writer
                .U8(dragon.DragonId)
                .U8(dragon.DragonState)
                .U32(dragon.CurrentValue)
                .U32(dragon.MaxValue);
        }

        writer
            .U8(fieldF2)                 // +0xf2 (1B)
            .U8(fieldF3)                 // +0xf3 (1B)
            .U32(fieldF4)                // +0xf4 (4B)
            .U32(reenterCooldownEndTime);// +0xf8 (4B)

        // +0xfc..+0xfe: u8[3] dragon_extra_flags
        for (int i = 0; i < 3; i++)
            writer.U8(i < dragonExtraFlags3.Length ? dragonExtraFlags3[i] : (byte)0);

        return writer
            .U8(fieldFF)                 // +0xff (1B)
            .Bytes();
    }

    /// <summary>N2291 (0x8f3) ENUM_NOTIPACKET_PRE_BAKAL_LOCAL_GAUGE (精确 12B / 0x0c: u32[3])。</summary>
    public static byte[] Notice2291(uint evilDragonGauge, uint iceDragonGauge, uint berserkDragonGauge)
        => new PacketWriter(Notice2291Bytes)
            .U32(evilDragonGauge)
            .U32(iceDragonGauge)
            .U32(berserkDragonGauge)
            .Bytes();

    // N1434 replaces the whole client map. Each row has one subtype (0).
    // The main weekly field already includes hard clears, so the third counter stays zero.
    public static byte[] Notice1434RaidCounts(ReadOnlySpan<(byte Type, uint Daily, uint Weekly)> rows)
    {
        if (rows.Length is 0 or > 9) throw new ArgumentOutOfRangeException(nameof(rows));
        var writer = new PacketWriter(1 + rows.Length * (Notice1434SingleRaidBytes - 1)).U8((byte)rows.Length);
        int seen = 0;
        foreach (var (type, daily, weekly) in rows)
        {
            if (type > 8 || (seen & (1 << type)) != 0) throw new ArgumentException("Invalid or duplicate raid", nameof(rows));
            seen |= 1 << type;
            writer.U8(type).U32(daily).U32(weekly).U32(0).U8(1).U8(0).U32(0).U32(weekly).U32(0);
        }
        return writer.Bytes();
    }

    // Raid lobby and Pre-Bakal both read the shared weekly count, but use
    // different fields. Never copy a reward count into an entry counter.
    public static byte[] MachineRevolutionRewards(uint used)
        => Notice1434SingleRaid(Client110BakalRaidPackets.RaidType, weeklyClearCount: used, subKind1Used: used);

    /// <summary>
    /// N1434 (0x59a) 团本每日/每周通关与奖励次数同步（DNF.exe 0x14399cb40 -> 0x1439a5590 -> g_RaidMgr+0x380）。
    /// 单团本单子项精确 28B：U8(1) + U8(raidType) + U32(daily) + U32(weekly) + U32(unk2) + U8(1) + U8(subType) + U32(kind0Used) + U32(kind1Used) + U32(subUnk)。
    /// 其中 subKind1Used 对应 PreBakalMgr::GetRemainingRewardCount (0x140e19ae0) 读取的 RaidMgr::GetUsedCount(8, 0, 1)。
    /// </summary>
    public static byte[] Notice1434SingleRaid(
        byte raidType,
        uint dailyClearCount = 0,
        uint weeklyClearCount = 0,
        uint unknown2 = 0,
        byte subType = 0,
        uint subKind0Used = 0,
        uint subKind1Used = 0,
        uint subUnknown = 0)
        => new PacketWriter(Notice1434SingleRaidBytes)
            .U8(1)
            .U8(raidType)
            .U32(dailyClearCount)
            .U32(weeklyClearCount)
            .U32(unknown2)
            .U8(1)
            .U8(subType)
            .U32(subKind0Used)
            .U32(subKind1Used)
            .U32(subUnknown)
            .Bytes();

    /// <summary>
    /// N2292 (0x8f4) ENUM_NOTIPACKET_PRE_BAKAL_CLEAR_REWARD (变长)。
    /// Layout: u32 clear_time_or_flag + u8 member_count + member_count * { u8 slot + u8 no_reward + 6 * { u8 count + count * (u32 id + u32 count + bytes[21]) } }。
    /// </summary>
    public static byte[] Notice2292(uint clearTimeOrFlag, IReadOnlyList<Client110PreBakalMemberReward> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count > 4)
            throw new ProtocolException("110CN N2292 supports at most 4 party members");

        int totalBytes = 5;
        for (int m = 0; m < members.Count; m++)
        {
            var member = members[m] ?? throw new ProtocolException("110CN N2292 member entry cannot be null");
            totalBytes += 2 + PreBakalRewardCategoryCount;
            if (member.Categories is { } categories)
            {
                if (categories.Count > PreBakalRewardCategoryCount)
                    throw new ProtocolException("110CN N2292 supports at most 6 reward categories per member");
                for (int c = 0; c < categories.Count; c++)
                {
                    if (categories[c] is { } items)
                    {
                        if (items.Count > byte.MaxValue)
                            throw new ProtocolException("110CN N2292 category item count exceeds byte limit");
                        totalBytes = checked(totalBytes + items.Count * PreBakalRewardItemBytes);
                    }
                }
            }
        }

        Span<byte> zeroOption = stackalloc byte[CustomOptionBytes];
        zeroOption.Clear();

        var writer = new PacketWriter(totalBytes)
            .U32(clearTimeOrFlag)
            .U8(checked((byte)members.Count));

        for (int m = 0; m < members.Count; m++)
        {
            var member = members[m];
            writer.U8(member.MemberSlotIndex).U8(member.NoRewardFlag);

            for (int c = 0; c < PreBakalRewardCategoryCount; c++)
            {
                var items = member.Categories is not null && c < member.Categories.Count ? member.Categories[c] : null;
                if (items is null || items.Count == 0)
                {
                    writer.U8(0);
                    continue;
                }

                writer.U8(checked((byte)items.Count));
                for (int k = 0; k < items.Count; k++)
                {
                    var item = items[k] ?? throw new ProtocolException("110CN N2292 reward item cannot be null");
                    writer.U32(item.ItemId).U32(item.ItemCount);
                    WriteCustomOption21(writer, item.CustomOptionData, zeroOption);
                }
            }
        }

        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // Internal Wire Helpers
    // -------------------------------------------------------------------------

    private static ReadOnlySpan<byte> SliceAfter13ByteHeader(ReadOnlySpan<byte> body, int logicalLength, string name)
    {
        if (body.Length < logicalLength)
            throw new ProtocolException($"110CN {name} requires at least {logicalLength} bytes (got {body.Length})");
        ValidateZeroTrailingPadding(body, logicalLength, name);
        return body.Slice(EmbeddedHeaderBytes, logicalLength - EmbeddedHeaderBytes);
    }

    private static void ValidateZeroTrailingPadding(ReadOnlySpan<byte> body, int logicalLength, string name)
    {
        int extra = body.Length - logicalLength;
        if (extra <= 0)
            return;
        if (extra > MaxCipherPaddingBytes)
            throw new ProtocolException($"110CN {name} has excess trailing bytes ({extra})");
        if (body.Slice(logicalLength).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"110CN {name} has non-zero trailing cipher padding");
    }

    /// <summary>
    /// 编码 N1474 (0x5c2) 军团副本倒计时通知（精确 8B：u32 durationSec + u32 startUnix）。
    /// DNF.exe 0x143fb6ef0 -> 0x14184dd40 写入 g_LegionTimerMgr+0x128(startUnix) / +0x130(startUnix+durationSec)，
    /// 驱动副本右上角“剩余时间 MM:SS”。
    /// </summary>
    public static byte[] Notice1474(uint durationSeconds, uint startUnixSeconds)
        => new PacketWriter(Notice1474Bytes)
            .U32(durationSeconds)
            .U32(startUnixSeconds)
            .Bytes();

    private static void WriteRewardMatrix(
        PacketWriter writer,
        IReadOnlyList<IReadOnlyList<Client110LegionRewardItem>?>? matrix,
        int memberCount,
        int slotsPerMember)
    {
        Span<byte> zeroOption = stackalloc byte[CustomOptionBytes];
        zeroOption.Clear();

        for (int m = 0; m < memberCount; m++)
        {
            var memberSlots = matrix is not null && m < matrix.Count ? matrix[m] : null;
            for (int s = 0; s < slotsPerMember; s++)
            {
                var item = memberSlots is not null && s < memberSlots.Count && memberSlots[s] is not null
                    ? memberSlots[s]!
                    : Client110LegionRewardItem.Empty;

                writer
                    .U32(item.ItemId)     // +0x00 (4B)
                    .U32(item.ItemCount)  // +0x04 (4B)
                    .U32(item.Field08)    // +0x08 (4B)
                    .U16(item.Field0C);   // +0x0c (2B)
                WriteCustomOption21(writer, item.CustomOptionData, zeroOption); // +0x0e..+0x22 (21B)
                writer
                    .U8(item.Pad23)       // +0x23 (1B)
                    .U16(item.Field24)    // +0x24 (2B)
                    .U16(item.Pad26);     // +0x26 (2B)
            }
        }
    }

    private static void WriteCustomOption21(PacketWriter writer, ImmutableArray<byte> data, ReadOnlySpan<byte> zero21)
    {
        if (data.IsDefaultOrEmpty)
        {
            writer.Raw(zero21);
            return;
        }
        if (data.Length != CustomOptionBytes)
            throw new ProtocolException($"110CN reward customOptionData must be exactly {CustomOptionBytes} bytes (got {data.Length})");
        writer.Raw(data.AsSpan());
    }

    private static void WriteFixedBytes4(PacketWriter writer, ReadOnlySpan<byte> flags)
    {
        for (int i = 0; i < 4; i++)
            writer.U8(i < flags.Length ? flags[i] : (byte)0);
    }
}
