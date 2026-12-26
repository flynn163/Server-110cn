using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Protocol;

// -----------------------------------------------------------------------------
// M1 高级地下城 / 代号：盖波加 / 共用半团本 C2S 请求模型
// -----------------------------------------------------------------------------

public sealed record Client110MeisterBoardingRequest(ImmutableArray<int> BoardingSlots);
public sealed record Client110MeisterChangeRoleRequest(uint RoleOrSlot);
public sealed record Client110MeisterRemainHpRequest(int RemainHpPercent);
public sealed record Client110MeisterHackingRequest(byte IsSuccess);
public sealed record Client110SemiRaidVoteRequest(byte Agree, uint VoteType);
public sealed record Client110DcodPickupAttributeRequest(uint AttributeId, uint Param);
public sealed record Client110DcodUseAttributeRequest(byte SlotIndex);
public sealed record Client110GaeBolgSelectRequest(uint Action, int Value);
public sealed record Client110WcvMonsterKillEntry(uint MonsterId, uint KillCount);
public sealed record Client110WcvDieMonsterRequest(ImmutableArray<Client110WcvMonsterKillEntry> Entries);
public sealed record Client110SolidarisUseBuffRequest(byte BuffIndex);

// -----------------------------------------------------------------------------
// M1 S2C 通知子结构模型
// -----------------------------------------------------------------------------

public readonly record struct Client110GridCoord(byte X, byte Y)
{
    public static Client110GridCoord Empty => new(0xFF, 0xFF);
}

public readonly record struct Client110NoblesseSemiGridNode(
    uint RoomAttrType,
    byte X,
    byte Y,
    byte Cleared = 0,
    byte Pad = 0)
{
    public static Client110NoblesseSemiGridNode Empty => new(0, 0xFF, 0xFF, 0, 0);
}

public readonly record struct Client110WcvMissionRewardSlot(sbyte RewardType, uint ParamA, uint ParamB);

public readonly record struct Client110SolidarisSubSlot(
    byte Flag = 0,
    int GridX = -1,
    int GridY = -1,
    byte StateA = 0,
    byte Cleared = 0)
{
    // C# struct 无参 new() 默认将所有字段清零 (GridX=0, GridY=0)，不会调用主构造默认参数；
    // 110CN DNF.exe 0xe718d1/0xe708b0 将 GridX=-1, GridY=-1 视为空槽，若为 (0,0) 会把起始房 (0,0)
    // 误判覆盖为最终节点 index=10，导致进图即卡死发 C45 (0,0)。
    public Client110SolidarisSubSlot() : this(0, -1, -1, 0, 0) { }
    public static Client110SolidarisSubSlot Empty => new(0, -1, -1, 0, 0);
}

public sealed record Client110SolidarisShipNode(
    uint NodeType,
    ImmutableArray<Client110SolidarisSubSlot> SubSlots)
{
    public static Client110SolidarisShipNode Empty { get; } = new(
        0,
        [Client110SolidarisSubSlot.Empty, Client110SolidarisSubSlot.Empty, Client110SolidarisSubSlot.Empty]);
}

public sealed record Client110GaeBolgRewardItem(
    uint ItemId,
    uint ItemCount,
    ImmutableArray<byte> ExtraData21 = default);

public sealed record Client110GaeBolgMemberReward(
    byte MemberSlotIndex,
    byte HasSpecialCardFlag,
    ImmutableArray<ImmutableArray<Client110GaeBolgRewardItem>> Categories);

public readonly record struct Client110UnknownForestRewardSlot(
    sbyte RewardType,
    int ItemId,
    int ItemCount)
{
    public static Client110UnknownForestRewardSlot Empty => new(-1, -1, 0);
}

public sealed record Client110UnknownForestMemberReward(
    byte MemberSlotIndex,
    ImmutableArray<Client110UnknownForestRewardSlot> Slots);

/// <summary>
/// 110CN M1 七组高级地下城与特殊图协议编解码器（全部字节偏移 100% 源自无壳 DNF.exe 反汇编实证）：
/// - 机械七战神实验室：C1986..1990, C2036, C2062 / ACK 1986,1988,1990 / N2181(162B), N2244(32B), N2248(16B)
/// - 毁坏的寂静城：C2007..2009 / ACK 2007 / N2192(26B)
/// - 贵族机要：暮色：C2083 / ACK 2083 / N2325(212B)
/// - 白云溪谷：C2129..2130 / ACK 2129,2130 / N2422(90B), N2423(30B)
/// - 索利达里斯：C2131..2132 / ACK 2131,2132(4B) / N2424(483B)
/// - 代号：盖波加：C2097..2099 / ACK 2097,2098(17B),2099(29B) / N2361(130B), N2362(变长)
/// - 共用半团本 + 均衡仲裁者/风暴逆鳞展示通知：C1735, C1991 / N2182(8B), N2183(36B), N2226(13B), N2306(str), N2386(8B), N2387(0B), N2441(4B), N2470(8B)
/// </summary>
public static class Client110AdvancedDungeonPackets
{
    public const int EmbeddedHeaderBytes = 13;

    // C2S Opcodes
    public const ushort SemiRaidFailOpcode = 1735;
    public const ushort MeisterStartOpcode = 1986;
    public const ushort MeisterSetBoardingOpcode = 1987;
    public const ushort MeisterChangeRoleOpcode = 1988;
    public const ushort MeisterRidableHpOpcode = 1989;
    public const ushort MeisterAttackedInterceptorOpcode = 1990;
    public const ushort SemiRaidVoteOpcode = 1991;
    public const ushort DcodStartOpcode = 2007;
    public const ushort DcodPickupAttributeOpcode = 2008;
    public const ushort DcodUseAttributeOpcode = 2009;
    public const ushort MeisterHackingOpcode = 2036;
    public const ushort MeisterPhase1SkipOpcode = 2062;
    public const ushort NoblesseSemiStartOpcode = 2083;
    public const ushort GaeBolgStartOpcode = 2097;
    public const ushort GaeBolgDifficultySelectOpcode = 2098;
    public const ushort GaeBolgAdviceSelectOpcode = 2099;
    public const ushort UnknownForestStartOpcode = 2127;
    public const ushort WhiteCloudValleyStartOpcode = 2129;
    public const ushort WhiteCloudValleyDieMonsterOpcode = 2130;
    public const ushort SolidarisStartOpcode = 2131;
    public const ushort SolidarisUseBuffOpcode = 2132;

    // S2C Notice Opcodes
    public const ushort MeisterInfoNoticeOpcode = 2181;
    public const ushort SemiRaidVoteStartNoticeOpcode = 2182;
    public const ushort SemiRaidVoteResultNoticeOpcode = 2183;
    public const ushort DcodInfoNoticeOpcode = 2192;
    public const ushort TingCareInfoNoticeOpcode = 2226;
    public const ushort MeisterClearedGridsNoticeOpcode = 2244;
    public const ushort MeisterComputerInfoNoticeOpcode = 2248;
    public const ushort SemiRaidMemberNoticeOpcode = 2306;
    public const ushort NoblesseSemiInfoNoticeOpcode = 2325;
    public const ushort GaeBolgInfoNoticeOpcode = 2361;
    public const ushort GaeBolgClearRewardNoticeOpcode = 2362;
    public const ushort PartyEnterStateNoticeOpcode = 2386;
    public const ushort PartyEnterLockNoticeOpcode = 2387;
    public const ushort UnknownForestInfoNoticeOpcode = 2418;
    public const ushort UnknownForestClearRewardNoticeOpcode = 2419;
    public const ushort UnknownForestRankingEventNoticeOpcode = 2420;
    public const ushort WhiteCloudValleyInfoNoticeOpcode = 2422;
    public const ushort WhiteCloudValleyMissionNoticeOpcode = 2423;
    public const ushort SolidarisInfoNoticeOpcode = 2424;
    public const ushort MistHellpartyValueNoticeOpcode = 2427;
    public const ushort ArbitratorGaugeNoticeOpcode = 2441;
    public const ushort ArbitratorHudNoticeOpcode = 2470;

    // 固定载荷字节数（C2S 含 13B WriteStruct 栈头者标注 Wire 长度）
    public const int C1987WireBytes = 45; // 13 + 32
    public const int C1988WireBytes = 17; // 13 + 4
    public const int C1989WireBytes = 17; // 13 + 4
    public const int C1991WireBytes = 18; // 13 + 5
    public const int C2008WireBytes = 21; // 13 + 8
    public const int C2009WireBytes = 1;  // WriteU8
    public const int C2036WireBytes = 14; // 13 + 1
    public const int C2098WireBytes = 21; // 13 + 8
    public const int C2099WireBytes = 21; // 13 + 8
    public const int C2130WireBytes = 93; // 13 + 80
    public const int C2132WireBytes = 1;  // WriteU8

    public const int SemiRaidStartAckFailExtraBytes = 20;
    public const int Ack2098SuccessBytes = 17;
    public const int Ack2099SuccessBytes = 29;
    public const int Ack2132SuccessBytes = 4;

    public const int N2181Bytes = 162;
    public const int N2182Bytes = 8;
    public const int N2183Bytes = 36;
    public const int N2192Bytes = 26;
    public const int N2226Bytes = 13;
    public const int N2244Bytes = 32;
    public const int N2248Bytes = 16;
    public const int N2325Bytes = 212;
    public const int N2361Bytes = 130;
    public const int N2386Bytes = 8;
    public const int N2418Bytes = 13;
    public const int N2419Bytes = 1208;
    public const int N2420Bytes = 8;
    public const int N2422Bytes = 90;
    public const int N2423Bytes = 30;
    public const int N2424Bytes = 483;
    public const int N2427Bytes = 5;
    public const int N2441Bytes = 4;
    public const int N2470Bytes = 8;

    /// <summary>
    /// 供 <see cref="Client110PacketCodec.TrimKnownC2SPadding"/> 使用的逻辑长度查表。
    /// 覆盖全部 9 个含 13B WriteStruct 栈头的 C2S、2 个单字节 WriteU8 C2S 及 2 个 0B 空体 C2S (C1990/C2127)。
    /// </summary>
    public static int? TryKnownC2SLength(ushort opcode, ReadOnlySpan<byte> body)
    {
        return opcode switch
        {
            MeisterSetBoardingOpcode when body.Length >= C1987WireBytes => C1987WireBytes,
            MeisterChangeRoleOpcode when body.Length >= C1988WireBytes => C1988WireBytes,
            MeisterRidableHpOpcode when body.Length >= C1989WireBytes => C1989WireBytes,
            MeisterAttackedInterceptorOpcode => 0,
            SemiRaidVoteOpcode when body.Length >= C1991WireBytes => C1991WireBytes,
            DcodPickupAttributeOpcode when body.Length >= C2008WireBytes => C2008WireBytes,
            DcodUseAttributeOpcode when body.Length >= C2009WireBytes => C2009WireBytes,
            MeisterHackingOpcode when body.Length >= C2036WireBytes => C2036WireBytes,
            GaeBolgDifficultySelectOpcode when body.Length >= C2098WireBytes => C2098WireBytes,
            GaeBolgAdviceSelectOpcode when body.Length >= C2099WireBytes => C2099WireBytes,
            UnknownForestStartOpcode => 0,
            WhiteCloudValleyDieMonsterOpcode when body.Length >= C2130WireBytes => C2130WireBytes,
            SolidarisUseBuffOpcode when body.Length >= C2132WireBytes => C2132WireBytes,
            _ => null
        };
    }

    // -------------------------------------------------------------------------
    // C2S Readers (同时兼容带 13B 栈头的原生线包与紧凑载荷单测包)
    // -------------------------------------------------------------------------

    private static ReadOnlySpan<byte> SliceStructPayload(ReadOnlySpan<byte> body, int payloadBytes, string label)
    {
        if (body.Length >= EmbeddedHeaderBytes + payloadBytes)
            return body.Slice(EmbeddedHeaderBytes, payloadBytes);
        if (body.Length >= payloadBytes)
            return body.Slice(0, payloadBytes);
        throw new ProtocolException($"110CN {label} requires at least {payloadBytes} payload bytes, got {body.Length}");
    }

    public static Client110MeisterBoardingRequest ReadC1987(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 32, "C1987 MEISTER_SET_BOARDING");
        var slots = ImmutableArray.CreateBuilder<int>(8);
        for (int i = 0; i < 8; i++)
            slots.Add(BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(i * 4, 4)));
        return new(slots.MoveToImmutable());
    }

    public static Client110MeisterChangeRoleRequest ReadC1988(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 4, "C1988 MEISTER_CHANGE_ROLE");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(payload));
    }

    public static Client110MeisterRemainHpRequest ReadC1989(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 4, "C1989 MEISTER_RIDABLE_REMAIN_HP");
        return new(BinaryPrimitives.ReadInt32LittleEndian(payload));
    }

    public static Client110SemiRaidVoteRequest ReadC1991(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 5, "C1991 SEMI_RAID_VOTE");
        return new(payload[0], BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4)));
    }

    public static Client110DcodPickupAttributeRequest ReadC2008(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 8, "C2008 DCOD_PICKUP_ATTRIBUTE");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4)));
    }

    public static Client110DcodUseAttributeRequest ReadC2009(ReadOnlySpan<byte> body)
    {
        if (body.Length < 1)
            throw new ProtocolException("110CN C2009 DCOD_USE_ATTRIBUTE requires 1 byte");
        return new(body[0]);
    }

    public static Client110MeisterHackingRequest ReadC2036(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 1, "C2036 MEISTER_HACKING");
        return new(payload[0]);
    }

    public static Client110GaeBolgSelectRequest ReadC2098(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 8, "C2098 GAEBOLG_DIFFICULTY_SELECT");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4)));
    }

    public static Client110GaeBolgSelectRequest ReadC2099(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 8, "C2099 GAEBOLG_ADVICE_SELECT");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4)));
    }

    public static Client110WcvDieMonsterRequest ReadC2130(ReadOnlySpan<byte> body)
    {
        var payload = SliceStructPayload(body, 80, "C2130 WCV_DIE_MONSTER");
        var entries = ImmutableArray.CreateBuilder<Client110WcvMonsterKillEntry>(10);
        for (int i = 0; i < 10; i++)
        {
            uint monsterId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(i * 8, 4));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(i * 8 + 4, 4));
            if (monsterId != 0 && count != 0)
                entries.Add(new(monsterId, count));
        }
        return new(entries.ToImmutable());
    }

    public static Client110SolidarisUseBuffRequest ReadC2132(ReadOnlySpan<byte> body)
    {
        if (body.Length < 1)
            throw new ProtocolException("110CN C2132 SOLIDARIS_USE_BUFF requires 1 byte");
        return new(body[0]);
    }

    // -------------------------------------------------------------------------
    // S2C Class 1 ACK Encoders
    // -------------------------------------------------------------------------

    /// <summary>通用成功无载荷 Class 1 ACK：U8(1)。适用于 ACK 1986/1988/1990/2007/2083/2097/2129/2130/2131。</summary>
    public static byte[] AckEmptySuccess()
        => Client110LegionPreBakalPackets.WrapClass1AckSuccess([]);

    /// <summary>通用半团本 START 失败 Class 1 ACK：U8(0) + U16(err) + U32(reasonParam) + I32[4](failedSlots)。</summary>
    public static byte[] AckSemiRaidStartFailure(ushort errorCode, uint reasonParam = 0, ReadOnlySpan<int> failedSlots = default)
    {
        var extra = new PacketWriter(SemiRaidStartAckFailExtraBytes).U32(reasonParam);
        for (int i = 0; i < 4; i++)
            extra.I32(i < failedSlots.Length ? failedSlots[i] : -1);
        return Client110LegionPreBakalPackets.WrapClass1AckFailure(errorCode, extra.Bytes());
    }

    /// <summary>ACK 2098 成功 (U8(1) + 17B)。</summary>
    public static byte[] Ack2098Success(
        uint action,
        short stageIndex,
        short difficulty,
        byte isConfirmed,
        uint paramA = 0,
        uint paramB = 0)
    {
        var payload = new PacketWriter(Ack2098SuccessBytes)
            .U32(action)
            .U16(unchecked((ushort)stageIndex))
            .U16(unchecked((ushort)difficulty))
            .U8(isConfirmed)
            .U32(paramA)
            .U32(paramB)
            .Bytes();
        return Client110LegionPreBakalPackets.WrapClass1AckSuccess(payload);
    }

    /// <summary>ACK 2099 成功 (U8(1) + 29B)。</summary>
    public static byte[] Ack2099Success(
        uint action,
        ReadOnlySpan<uint> candidateAdviceIds,
        uint selectedIndex,
        byte flag = 1,
        uint paramA = 0,
        uint paramB = 0)
    {
        var w = new PacketWriter(Ack2099SuccessBytes).U32(action);
        for (int i = 0; i < 3; i++)
            w.U32(i < candidateAdviceIds.Length ? candidateAdviceIds[i] : 0u);
        w.U32(selectedIndex).U8(flag).U32(paramA).U32(paramB);
        return Client110LegionPreBakalPackets.WrapClass1AckSuccess(w.Bytes());
    }

    /// <summary>ACK 2132 成功 (U8(1) + 4B: u32 buffIndex)。</summary>
    public static byte[] Ack2132Success(uint buffIndex)
        => Client110LegionPreBakalPackets.WrapClass1AckSuccess(new PacketWriter(Ack2132SuccessBytes).U32(buffIndex).Bytes());

    // -------------------------------------------------------------------------
    // S2C Notice Encoders (全部字节长度与 DNF.exe 反汇编严格一致)
    // -------------------------------------------------------------------------

    /// <summary>N2181 (0x885) MEISTER_LABORATORY_INFO — 精确 162B (0xA2)。</summary>
    public static byte[] N2181MeisterInfo(
        int phase,
        int state,
        uint subState = 0,
        uint remainTimeSec = 1800,
        uint elapsedTimeSec = 0,
        uint enterDeadlineTs = 0,
        byte flagA = 0,
        int driverRole = 4,
        byte flagB = 0,
        ReadOnlySpan<int> memberRoles = default,
        ReadOnlySpan<uint> partProgress = default,
        ReadOnlySpan<Client110GridCoord> clearedGrids = default,
        ReadOnlySpan<uint> gridExtStates = default,
        uint securityLevel = 0)
    {
        var w = new PacketWriter(N2181Bytes)
            .I32(phase)
            .I32(state)
            .U32(subState)
            .U32(remainTimeSec)
            .U32(elapsedTimeSec)
            .U32(enterDeadlineTs)
            .U8(flagA)
            .I32(driverRole)
            .U8(flagB);
        for (int i = 0; i < 4; i++)
            w.I32(i < memberRoles.Length ? memberRoles[i] : 4);
        for (int i = 0; i < 4; i++)
            w.U32(i < partProgress.Length ? partProgress[i] : 0u);
        for (int i = 0; i < 16; i++)
        {
            var c = i < clearedGrids.Length ? clearedGrids[i] : Client110GridCoord.Empty;
            w.U8(c.X).U8(c.Y);
        }
        for (int i = 0; i < 16; i++)
            w.U32(i < gridExtStates.Length ? gridExtStates[i] : 0u);
        w.U32(securityLevel);
        return w.Bytes();
    }

    /// <summary>N2244 (0x8C4) MEISTER_LABORATORY_CLEARED_GRIDS — 精确 32B (16×{u8 x, u8 y})。</summary>
    public static byte[] N2244MeisterClearedGrids(ReadOnlySpan<Client110GridCoord> clearedGrids)
    {
        var w = new PacketWriter(N2244Bytes);
        for (int i = 0; i < 16; i++)
        {
            var c = i < clearedGrids.Length ? clearedGrids[i] : Client110GridCoord.Empty;
            w.U8(c.X).U8(c.Y);
        }
        return w.Bytes();
    }

    /// <summary>N2248 (0x8C8) MEISTER_LABORATORY_COMPUTER_INFO — 精确 16B。</summary>
    public static byte[] N2248MeisterComputerInfo(uint param0 = 0, uint param1 = 0, uint param2 = 0, uint alertState = 0)
        => new PacketWriter(N2248Bytes).U32(param0).U32(param1).U32(param2).U32(alertState).Bytes();

    /// <summary>N2192 (0x890) DESTROYED_CASTLE_OF_DEAD_INFO — 精确 26B (0x1A)。</summary>
    public static byte[] N2192DcodInfo(
        int state,
        uint subState = 0,
        byte flag = 0,
        uint elapsedOrRemainSec = 1800,
        uint extraParam = 0,
        uint enterDeadlineTs = 0,
        ReadOnlySpan<byte> attrStates = default)
    {
        var w = new PacketWriter(N2192Bytes)
            .I32(state)
            .U32(subState)
            .U8(flag)
            .U32(elapsedOrRemainSec)
            .U32(extraParam)
            .U32(enterDeadlineTs);
        for (int i = 0; i < 5; i++)
            w.U8(i < attrStates.Length ? attrStates[i] : (byte)0);
        return w.Bytes();
    }

    /// <summary>N2325 (0x915) NOBLESSE_CODE_SEMIRAID_INFO — 精确 212B (0xD4)。</summary>
    public static byte[] N2325NoblesseSemiInfo(
        int state,
        uint subState = 0,
        uint elapsedOrRemainSec = 1800,
        uint extraParam = 0,
        uint enterDeadlineTs = 0,
        ReadOnlySpan<Client110NoblesseSemiGridNode> gridNodes = default,
        ReadOnlySpan<uint> eventIds = default)
    {
        var w = new PacketWriter(N2325Bytes)
            .I32(state)
            .U32(subState)
            .U32(elapsedOrRemainSec)
            .U32(extraParam)
            .U32(enterDeadlineTs);
        for (int i = 0; i < 16; i++)
        {
            var n = i < gridNodes.Length ? gridNodes[i] : Client110NoblesseSemiGridNode.Empty;
            w.U32(n.RoomAttrType).U8(n.X).U8(n.Y).U8(n.Cleared).U8(n.Pad);
        }
        for (int i = 0; i < 16; i++)
            w.U32(i < eventIds.Length ? eventIds[i] : 0u);
        return w.Bytes();
    }

    /// <summary>N2422 (0x976) WHITE_CLOUD_VALLEY_INFO — 精确 90B (0x5A)。</summary>
    public static byte[] N2422WhiteCloudValleyInfo(
        int state,
        uint subState = 0,
        byte flag = 0,
        uint elapsedOrRemainSec = 1800,
        uint progressScore = 0,
        uint paramB = 0,
        uint enterDeadlineTs = 0,
        ReadOnlySpan<uint> killedTargets = default,
        ReadOnlySpan<uint> areaStates = default,
        uint progressGauge = 0,
        short activeRoomX = -1,
        short activeRoomY = 0,
        sbyte difficulty = 0)
    {
        var w = new PacketWriter(N2422Bytes)
            .I32(state)
            .U32(subState)
            .U8(flag)
            .U32(elapsedOrRemainSec)
            .U32(progressScore)
            .U32(paramB)
            .U32(enterDeadlineTs);
        for (int i = 0; i < 10; i++)
            w.U32(i < killedTargets.Length ? killedTargets[i] : 0u);
        for (int i = 0; i < 4; i++)
            w.U32(i < areaStates.Length ? areaStates[i] : 0u);
        w.U32(progressGauge)
         .U16(unchecked((ushort)activeRoomX))
         .U16(unchecked((ushort)activeRoomY))
         .U8(unchecked((byte)difficulty));
        return w.Bytes();
    }

    /// <summary>N2423 (0x977) WHITE_CLOUD_VALLEY_MISSION — 精确 30B (0x1E)。</summary>
    public static byte[] N2423WhiteCloudValleyMission(
        uint missionNo,
        uint missionState,
        uint currentProgress,
        Client110WcvMissionRewardSlot slot0 = default,
        Client110WcvMissionRewardSlot slot1 = default)
    {
        return new PacketWriter(N2423Bytes)
            .U32(missionNo)
            .U32(missionState)
            .U32(currentProgress)
            .U8(unchecked((byte)slot0.RewardType)).U32(slot0.ParamA).U32(slot0.ParamB)
            .U8(unchecked((byte)slot1.RewardType)).U32(slot1.ParamA).U32(slot1.ParamB)
            .Bytes();
    }

    /// <summary>N2424 (0x978) SOLIDARIS_INFO — 精确 483B (0x1E3)。</summary>
    public static byte[] N2424SolidarisInfo(
        int state,
        uint subState = 0,
        ulong timeOrFlags = 1800,
        uint paramA = 0,
        uint enterDeadlineTs = 0,
        uint paramB = 0,
        ushort currentNodeX = 0,
        ushort currentNodeY = 0,
        IReadOnlyList<Client110SolidarisShipNode>? nodes = null,
        ReadOnlySpan<uint> shipBuffLevels = default)
    {
        var w = new PacketWriter(N2424Bytes)
            .I32(state)
            .U32(subState)
            .U64(timeOrFlags)
            .U32(paramA)
            .U32(enterDeadlineTs)
            .U32(paramB)
            .U16(currentNodeX)
            .U16(currentNodeY);
        for (int i = 0; i < 11; i++)
        {
            var node = nodes is not null && i < nodes.Count ? nodes[i] : Client110SolidarisShipNode.Empty;
            w.U32(node.NodeType);
            for (int j = 0; j < 3; j++)
            {
                var sub = !node.SubSlots.IsDefault && j < node.SubSlots.Length ? node.SubSlots[j] : Client110SolidarisSubSlot.Empty;
                w.U8(sub.Flag).I32(sub.GridX).I32(sub.GridY).U8(sub.StateA).U8(sub.Cleared);
            }
        }
        for (int i = 0; i < 11; i++)
            w.U32(i < shipBuffLevels.Length ? shipBuffLevels[i] : 0u);
        return w.Bytes();
    }

    /// <summary>
    /// N2361 (0x939) CODENAME_GAEBOLG_INFO — 精确 130B (0x82)。
    /// DNF.exe 反汇编实证 (0xa95ea0 / 0xa96080 / 0xa95980 / 0xa95667 / 0xa92f10 / 0xa98640)：
    /// - +0x00 stageIndex -> [mgr+0x28]
    /// - +0x20 myPartySlot (0..3) -> [mgr+0x2c]，决定 0xa95980 电梯检查本人是否已选七战神卡与 0xa96080 本人 Buff 汇总
    /// - +0x30 isStageCleared (0/1) -> [mgr+0x30]，本层领主通关进电梯置 1，驱动 0xa92f10 选卡检查与 0xa98640/0xa90b7f 阶段等级
    /// - +0x35 isSpecialBossActive (isClearedHerz) -> [mgr+0x144]，驱动 0xa84440 置位 c:is_cleared_herz 并切换 Boss 血条至盖波加本体
    /// - +0x46..+0x51 activeSecurityDevices[3] (3×I32) -> [mgr+0x70] vector，进图 0xa95667/0xa98640 查 [security device info] 施加当层安全装置与怪物阶段属性 Buff
    /// - +0x52..+0x81 memberAdviceIds12[4×3] (12×I32) -> [mgr+0x90..+0xbf]，4 队员 × F1~F3 七战神支援卡 Buff ID (1..36，未选 -1)，0xa95980 查 [myPartySlot][stageIndex]==-1 触发 C2099(1)，0xa96080 查 [meister advice info] 生效每阶段 Buff
    /// </summary>
    public static byte[] N2361GaeBolgInfo(
        int stageIndex,
        int state,
        uint subState = 0,
        uint remainTimeSec = 1800,
        uint currentDifficulty = 0,
        uint totalScore = 0,
        int extraScoreOrRank = -1,
        uint retryCount = 0,
        uint myPartySlot = 0,
        uint enterDeadlineTs = 0,
        uint elapsedTimeSec = 0,
        uint uiPhaseParam = 0,
        byte isStageCleared = 0,
        uint specialStageParam = 0,
        byte isSpecialBossActive = 0,
        ReadOnlySpan<uint> stageDifficulties = default,
        ReadOnlySpan<int> activeSecurityDevices = default,
        ReadOnlySpan<int> memberAdviceIds12 = default)
    {
        var w = new PacketWriter(N2361Bytes)
            .I32(stageIndex)
            .I32(state)
            .U32(subState)
            .U32(remainTimeSec)
            .U32(currentDifficulty)
            .U32(totalScore)
            .I32(extraScoreOrRank)
            .U32(retryCount)
            .U32(myPartySlot)
            .U32(enterDeadlineTs)
            .U32(elapsedTimeSec)
            .U32(uiPhaseParam)
            .U8(isStageCleared)
            .U32(specialStageParam)
            .U8(isSpecialBossActive);
        for (int i = 0; i < 4; i++)
            w.U32(i < stageDifficulties.Length ? stageDifficulties[i] : 0u);
        for (int i = 0; i < 3; i++)
            w.I32(i < activeSecurityDevices.Length ? activeSecurityDevices[i] : -1);
        for (int i = 0; i < 12; i++)
            w.I32(i < memberAdviceIds12.Length ? memberAdviceIds12[i] : -1);
        return w.Bytes();
    }

    /// <summary>N2362 (0x93A) CODENAME_GAEBOLG_CLEAR_REWARD — 变长嵌套奖励包。</summary>
    public static byte[] N2362GaeBolgClearReward(uint totalRewardPoint, IReadOnlyList<Client110GaeBolgMemberReward> members)
    {
        int totalBytes = 5;
        for (int m = 0; m < members.Count; m++)
        {
            totalBytes += 8; // MemberSlotIndex(1) + HasSpecialCardFlag(1) + 6 * itemCount(1)
            var categories = members[m].Categories;
            if (!categories.IsDefault)
            {
                int catCount = Math.Min(6, categories.Length);
                for (int cat = 0; cat < catCount; cat++)
                {
                    if (!categories[cat].IsDefault)
                        totalBytes += categories[cat].Length * 29; // ItemId(4) + ItemCount(4) + ExtraData21(21)
                }
            }
        }

        var w = new PacketWriter(totalBytes)
            .U32(totalRewardPoint)
            .U8(checked((byte)members.Count));
        foreach (var member in members)
        {
            w.U8(member.MemberSlotIndex).U8(member.HasSpecialCardFlag);
            for (int cat = 0; cat < 6; cat++)
            {
                var items = !member.Categories.IsDefault && cat < member.Categories.Length
                    ? member.Categories[cat]
                    : ImmutableArray<Client110GaeBolgRewardItem>.Empty;
                w.U8(checked((byte)items.Length));
                foreach (var item in items)
                {
                    w.U32(item.ItemId).U32(item.ItemCount);
                    byte[] extra = new byte[21];
                    if (!item.ExtraData21.IsDefaultOrEmpty)
                        item.ExtraData21.AsSpan(0, Math.Min(21, item.ExtraData21.Length)).CopyTo(extra);
                    w.Raw(extra);
                }
            }
        }
        return w.Bytes();
    }

    /// <summary>N2182 (0x886) SEMI_RAID_VOTE_START — 精确 8B。</summary>
    public static byte[] N2182SemiRaidVoteStart(uint voteType, uint subParam = 0)
        => new PacketWriter(N2182Bytes).U32(voteType).U32(subParam).Bytes();

    /// <summary>N2183 (0x887) SEMI_RAID_VOTE_RESULT — 精确 36B。</summary>
    public static byte[] N2183SemiRaidVoteResult(uint voteState, ReadOnlySpan<uint> memberVotes = default)
    {
        var w = new PacketWriter(N2183Bytes).U32(voteState);
        for (int i = 0; i < 8; i++)
            w.U32(i < memberVotes.Length ? memberVotes[i] : 0u);
        return w.Bytes();
    }

    /// <summary>N2226 (0x8B2) TINGCARE_INFO — 精确 13B。</summary>
    public static byte[] N2226TingCareInfo(uint dungeonType, byte serverGroup, uint channelNo, uint targetParam = 0)
        => new PacketWriter(N2226Bytes).U32(dungeonType).U8(serverGroup).U32(channelNo).U32(targetParam).Bytes();

    /// <summary>N2306 (0x902) SEMIRAID_MEMBER_NOTICE — Recv_ReadStr(u32 byteLen + GBK bytes)。</summary>
    public static byte[] N2306SemiRaidMemberNotice(string characterName)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] nameBytes = Encoding.GetEncoding(54936).GetBytes(characterName ?? "");
        return new PacketWriter(4 + nameBytes.Length).U32((uint)nameBytes.Length).Raw(nameBytes).Bytes();
    }

    /// <summary>N2427 (0x97B) MIST_HELLPARTY_VALUE — 精确 5B (U32 迷雾注视度 + U8 账号当日已用奖励次数，客户端显示 limit - used)。</summary>
    public static byte[] N2427MistHellpartyValue(uint gaugeValue, byte usedRewardCount)
        => new PacketWriter(N2427Bytes).U32(gaugeValue).U8(usedRewardCount).Bytes();

    /// <summary>N2441 (0x989) ARBITRATOR_GAUGE — 精确 4B (天平计量 0..200，客户端满格线 100)。</summary>
    public static byte[] N2441ArbitratorGauge(uint gaugeValue)
        => new PacketWriter(N2441Bytes).U32(gaugeValue).Bytes();

    /// <summary>N2470 (0x9A6) ARBITRATOR_HUD — 精确 8B。</summary>
    public static byte[] N2470ArbitratorHud(uint expireTimestamp, uint param = 0)
        => new PacketWriter(N2470Bytes).U32(expireTimestamp).U32(param).Bytes();

    /// <summary>ACK2127 (0x84F) UNKNOWN_FOREST_START — 成功 1B [1] (DNF.exe 0xe60e10 -> 0xe623d0)。</summary>
    public static byte[] AckUnknownForestStartSuccess() => [1];

    /// <summary>
    /// ACK2127 (0x84F) UNKNOWN_FOREST_START — 失败 39B (DNF.exe 0xe623d0):
    /// U8(0) + U16(errCode) + U32(subErrCode) + I32[8](memberErrCodes, 默认 -1)。
    /// </summary>
    public static byte[] AckUnknownForestStartFailure(
        ushort errorCode,
        uint subErrorCode = 0,
        ReadOnlySpan<int> memberErrorCodes = default)
    {
        var w = new PacketWriter(39).U8(0).U16(errorCode).U32(subErrorCode);
        for (int i = 0; i < 8; i++)
            w.I32(i < memberErrorCodes.Length ? memberErrorCodes[i] : -1);
        return w.Bytes();
    }

    /// <summary>
    /// N2418 (0x972) UNKNOWN_FOREST_INFO — 精确 13B (DNF.exe 0xe60fe0 -> 0xe639a0):
    /// I32(state: 7=空闲/1=进行/3=通关横幅/5=结算) + I32(subState: state=5 时 2=失败, 0/1=开奖励窗 0x247)
    /// + U32(remainTimeSec, 总时限 2100s) + U8(reserved=8)。
    /// </summary>
    public static byte[] N2418UnknownForestInfo(int state, int subState = 0, uint remainTimeSec = 0, byte reserved = 8)
        => new PacketWriter(N2418Bytes).I32(state).I32(subState).U32(remainTimeSec).U8(reserved).Bytes();

    /// <summary>
    /// N2419 (0x973) UNKNOWN_FOREST_CLEAR_REWARD_INFO — 精确 1208B (DNF.exe 0xe60e70 -> 0xe64990):
    /// U32(headerFlag) + U32(reserved=0) + MemberReward[8](每槽 150B = U16 pad + I32 lastValidIndex + RewardSlot[16]*9B)。
    /// lastValidIndex 为闭区间上界（无奖励填 -1，有 N 件填 N-1，最大 15）。
    /// </summary>
    public static byte[] N2419UnknownForestClearReward(
        uint headerFlag,
        IReadOnlyList<Client110UnknownForestMemberReward>? memberRewards = null)
    {
        var bySlot = new Client110UnknownForestMemberReward?[8];
        if (memberRewards is not null)
        {
            foreach (var entry in memberRewards)
            {
                if (entry is not null && entry.MemberSlotIndex < 8)
                    bySlot[entry.MemberSlotIndex] = entry;
            }
        }

        var w = new PacketWriter(N2419Bytes).U32(headerFlag).U32(0);
        for (int m = 0; m < 8; m++)
        {
            w.U16(0);
            var member = bySlot[m];
            var slots = member?.Slots ?? ImmutableArray<Client110UnknownForestRewardSlot>.Empty;
            int validCount = Math.Min(16, slots.Length);
            w.I32(validCount > 0 ? validCount - 1 : -1);
            for (int s = 0; s < 16; s++)
            {
                var slot = s < validCount ? slots[s] : Client110UnknownForestRewardSlot.Empty;
                w.U8(unchecked((byte)slot.RewardType)).I32(slot.ItemId).I32(slot.ItemCount);
            }
        }
        return w.Bytes();
    }

    /// <summary>N2420 (0x974) UNKNOWN_FOREST_RANKING_EVENT — 精确 8B (DNF.exe 0x7c92a0 -> 0xe63d30)。</summary>
    public static byte[] N2420UnknownForestRankingEvent(uint valueA, uint valueB)
        => new PacketWriter(N2420Bytes).U32(valueA).U32(valueB).Bytes();
}
