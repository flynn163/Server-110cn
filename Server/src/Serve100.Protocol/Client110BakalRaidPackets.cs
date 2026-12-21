using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 巴卡尔与共享攻坚 C2S 零填充修剪规范描述，供主协调器统一注册至 <see cref="Client110PacketCodec"/>。
/// </summary>
public sealed record Client110BakalC2SPaddingSpec(
    ushort Opcode,
    int? FixedLength,
    bool HasEmbedded13ByteHeader,
    Func<ReadOnlySpan<byte>, int?> LengthResolver);

/// <summary>
/// 110CN C656 建团请求（相比 100 级末尾新增 1B ModeRadioOrHardFlag，巴卡尔普通=0/困难=1）。
/// </summary>
public sealed record Client110RaidCreateRequest(
    byte RaidType,
    byte[] TitleBytes,
    byte SingleRaw,
    byte HardRaw,
    byte SingleSubtypeRaw,
    byte RecruitRolesRaw,
    byte ModeRadioOrHardFlag)
{
    public bool IsBakalHard => RaidType == Client110BakalRaidPackets.RaidType
        && (HardRaw != 0 || ModeRadioOrHardFlag != 0);
}

/// <summary>
/// 110CN C662 修改攻坚队请求（相比 100 级末尾新增 1B ModeRadioOrHardFlag）。
/// </summary>
public sealed record Client110RaidUpdateRequest(
    byte RaidType,
    byte[] TitleBytes,
    byte OptionRaw,
    byte ModeRadioOrHardFlag)
{
    public bool IsBakalHard => RaidType == Client110BakalRaidPackets.RaidType && ModeRadioOrHardFlag != 0;
}

/// <summary>
/// 110CN 攻坚队成员视图：在 100 级 <see cref="LocalRaidMemberView"/> 尾字段 RawB4Bool 后追加 1B RawC4（默认 0）。
/// </summary>
public sealed record Client110RaidMemberView(
    LocalRaidMemberView Base,
    byte RawC4 = 0);

/// <summary>
/// 110CN 攻坚队元数据视图：内嵌 110CN Leader 成员（含 +1B RawC4）。
/// </summary>
public sealed record Client110RaidMetadataView(
    uint Id,
    byte[] TitleBytes,
    byte RaidType,
    byte StateRaw,
    byte SubstateRaw,
    uint Raw40,
    LocalRaidMetadataFlagsView Flags,
    Client110RaidMemberView Leader);

/// <summary>
/// 110CN 攻坚队列表行（用于 N577 与 N743）。
/// </summary>
public sealed record Client110RaidListRow(
    Client110RaidMetadataView Metadata,
    byte ListRaw110);

/// <summary>
/// 110CN N587 单张翻牌奖励卡（37B = 16B 原结构 + 21B 词条成长/自定义属性块）。
/// </summary>
public sealed record Client110RaidRewardCardView(
    byte CardTypeRaw,
    uint ItemId,
    ushort Count,
    byte IsGoldRaw,
    uint Param1Raw = 0,
    uint Param2Raw = 0,
    byte[]? CustomOptionGrowthBlock21 = null);

/// <summary>
/// 110CN N587 玩家翻牌奖励行。
/// </summary>
public sealed record Client110RaidRewardPlayerView(
    ushort MemberUid,
    byte SlotRaw,
    byte[] NameBytes,
    byte FlagRaw,
    IReadOnlyList<Client110RaidRewardCardView> Cards);

/// <summary>
/// 110CN N2068 单条竞拍品（12B 固定头 + 仅当 HasItemCore188 == 1 时紧跟 188B ItemCore）。
/// </summary>
public sealed record Client110BiddingItemView(
    uint TemplateId,
    uint Count,
    byte Raw8BaseFlag = 0,
    byte Flag34SpecialType = 0,
    byte Flag30TierOrSpecial = 0,
    byte HasItemCore188 = 0,
    byte[]? ItemCore188 = null);

/// <summary>
/// N2293 小队 Buff 槽（固定 20 槽，每槽 8B；BuffId == 0x19 表示 NONE）。
/// </summary>
public readonly record struct Client110BakalBuffSlot(uint BuffId, uint ExpireUnixSec)
{
    public static Client110BakalBuffSlot Empty => new(Client110BakalRaidPackets.BuffIdNone, 0);
}

/// <summary>
/// N2293 单支小队状态记录（172B = 3*U32 + 20*{U32, U32}）。
/// DNF.exe 0x11f4c7f..0x11f4e0c 实证：第 3 个 U32 字段（+0x08）为本队/全团剩余复活币次数（客户端写入 g_RaidMgr+0x2c8 = partyCoinLimit - value）。
/// </summary>
public sealed record Client110BakalPartyInfoView(
    uint PartyIndex,
    uint CurrentLocation,
    uint PartyStateOrCooldown,
    IReadOnlyList<Client110BakalBuffSlot>? BuffSlots = null);

/// <summary>
/// N2294 单只大地图怪物记录（19B = 4*U32 + 3*I8）。
/// </summary>
public sealed record Client110BakalMonsterInfoView(
    uint MonsterType,
    uint Location,
    uint ObjectState,
    uint HpOrParam,
    sbyte AuxSigned0 = 0,
    sbyte AuxSigned1 = 0,
    sbyte AuxSigned2 = 0);

/// <summary>
/// N2296 巴卡尔 5 种小队增益库存与激活同步（13B）。
/// </summary>
public sealed record Client110BakalConsumableSyncView(
    byte ItemCount0,
    byte ItemCount1,
    byte ItemCount2,
    byte ItemCount3,
    byte ItemCount4,
    uint ActiveBuffId,
    uint TargetPartyIndex);

/// <summary>
/// N2297 巴卡尔战报广播（18B）。
/// </summary>
public sealed record Client110BakalBattleLogView(
    byte MsgType,
    byte PartyIconIndex,
    uint Param0,
    uint Param1BuffId1 = Client110BakalRaidPackets.BuffIdNone,
    uint Param2BuffId2 = Client110BakalRaidPackets.BuffIdNone,
    uint Reserved = 0);

/// <summary>
/// N2351/N2352 单条投票成员状态槽（8B = U16 memberUid + U16 pad + U32 state）。
/// </summary>
public readonly record struct Client110BakalVoteSlot(ushort MemberUid, uint MemberVoteState);

/// <summary>
/// N2351/N2352 攻坚投票窗口通知（181B = 13B 全 0 占位 + U32 voteId + U32 voteStatus + 20*8B）。
/// </summary>
public sealed record Client110BakalVoteView(
    uint VoteId,
    uint VoteStatus,
    IReadOnlyList<Client110BakalVoteSlot> MemberVotes);

/// <summary>
/// C1353 查询攻坚队附加信息请求（5B，无 13B 哑头：U8 mode + U32 raidId）。
/// </summary>
public sealed record Client110RaidInfoQueryRequest(byte Mode, uint RaidId);

/// <summary>
/// C2061 地下城直接移动/营地悬空港与跨格传送门入场请求（45B，跳过前 13B 未初始化包头）。
/// </summary>
public sealed record Client110DungeonDirectMoveRequest(
    int DungeonId,
    uint Difficulty,
    int StartRoomX,
    int StartRoomY,
    int SpawnPixelX,
    int SpawnPixelY,
    int SpawnParamA,
    int SpawnParamB);

/// <summary>
/// C2069 巴卡尔副本/区域战斗同步请求（39B，跳过前 13B 未初始化包头）。
/// </summary>
public sealed record Client110BakalDungeonSyncRequest(
    uint Param0,
    uint Param1,
    byte Const1,
    uint ConstFF000000,
    byte ConstFF,
    ushort Arg3,
    ushort Arg4,
    ushort ConstFFFF,
    ushort Arg5,
    ushort Arg6,
    ushort Const0000,
    byte[]? RawRoomExtension = null)
{
    /// <summary>
    /// 提取 C2069 偏移 +21..+38 的 18B 原生 ST_MOVE_MAP_OPTION（与 N29 +13..+30 RoomExtension 逐字节同构）。
    /// </summary>
    public byte[] ToRoomExtension18()
    {
        if (RawRoomExtension is { Length: Client110DungeonPackets.RoomExtensionBytes } raw)
            return raw;
        return new PacketWriter(Client110DungeonPackets.RoomExtensionBytes)
            .U8(Const1)
            .U32(ConstFF000000)
            .U8(ConstFF)
            .U16(Arg3)
            .U16(Arg4)
            .U16(ConstFFFF)
            .U16(Arg5)
            .U16(Arg6)
            .U16(Const0000)
            .Bytes();
    }
}

/// <summary>
/// C2068 巴卡尔切图/战斗伤害贡献统计上报（121B = 13B 头 + I32(-1) + U32(dungeonOrMode) + U32(sub) + 12*U64）。
/// </summary>
public sealed record Client110BakalCombatReportRequest(
    uint DungeonOrMode,
    uint SubValue,
    ulong[] Stats12);

/// <summary>
/// N2308 巴卡尔战报结算单槽记录（108B = U32 charId + 8B 保留 + 12*U64，全包固定 12 槽 = 1296B）。
/// </summary>
public sealed record Client110BakalCombatReportEntryView(
    uint CharacterId,
    ulong[] Stats12);

/// <summary>
/// C2070 巴卡尔怪物血量万分比上报请求（23B，跳过前 13B 未初始化包头）。
/// </summary>
public sealed record Client110BakalMonsterHpReportRequest(
    byte FlagByte,
    uint LocationId,
    uint HpPer10000,
    byte Const4);

/// <summary>
/// C2071 使用巴卡尔团本增益/消耗品请求（17B，跳过前 13B 未初始化包头）。
/// </summary>
public sealed record Client110BakalUseBuffRequest(uint BakalBuffOrItemId);

/// <summary>
/// C2073 营地传送/撤退请求（17B，跳过前 13B 未初始化包头；targetBaseId ∈ {2,3,4}）。
/// </summary>
public sealed record Client110BakalRetreatRequest(uint TargetBaseId);

/// <summary>
/// C2088 发起/表决攻坚投票请求（18B，跳过前 13B 未初始化包头）。
/// </summary>
public sealed record Client110BakalVoteRequest(byte ActionOrChoice, uint VoteId);

/// <summary>
/// C2120 攻坚招募/备战刷新请求（1B，无 13B 哑头）。
/// </summary>
public sealed record Client110BakalRefreshQueryRequest(byte Flag);

/// <summary>
/// 110CN 机械崛起：巴卡尔攻坚战（RaidType=8, Channel=82, Town=152）协议编解码器。
/// 严格按照逆向规范 spec-m0-bakal-raid.json（110CN DNF.exe, ImageBase=0x140000000）逐字节实现：
/// - DIFF-01: C656 / C662 末尾 +1B modeRadioOrHardFlag
/// - DIFF-02: N577 / N578 / N743 每个 RaidMember 末尾 +1B RawC4
/// - DIFF-03: N587 每张奖励卡 37B（16B + 21B 词条成长块）；N588 严格 10B
/// - DIFF-04: N2068 每条竞拍品 U32+U32+4*U8，仅当 hasItemCore188 == 1 时紧跟 188B ItemCore
/// - DIFF-05: C2069/C2070/C2071/C2073/C2088 跳前 13B 未初始化包头；N2351/N2352 前置 13B 全 0 占位
/// </summary>
public static class Client110BakalRaidPackets
{
    public const byte RaidType = 8;
    public const ushort ChannelId = 82;
    public const byte ChannelType = 82;
    public const ushort TownId = 152;
    public const ushort WaitingAreaId = 1;
    public const ushort MainBaseAreaId = 2;
    public const ushort NorthBaseAreaId = 3;
    public const ushort SouthBaseAreaId = 4;

    public const uint MainBaseLocationId = 52;   // 0x34 -> targetBaseId 2
    public const uint NorthBaseLocationId = 53;  // 0x35 -> targetBaseId 3
    public const uint SouthBaseLocationId = 54;  // 0x36 -> targetBaseId 4
    public const uint MapLocationMin = 1;
    public const uint MapLocationMax = 54;
    public const uint MapLocationNormalizeSource = 56; // 0x38 -> 0x34 (52)

    public const uint BuffIdNone = 0x19u;        // 25 = NONE
    public const uint MaxHpPer10000 = 10000u;

    // 原生 DNF.exe (0x11f4060 / 0xe79ba0 / 0xe78910 / 0xe76270 / 0xe78ff0 / 0xe7aad0) 与 ClientBakalResourceScript.cos
    // 实证的 25 项 BuffId 枚举：0..4 为 5 项指挥官支援，5..24 为 20 项怪物击杀 Buff，0x19 (25) 为 NONE。
    public const uint RaidBuffAllImmune = 0u;             // 0x00 指挥官支援[0]: 飒拉·维恩《高贵的义务》(60s 全异常免疫)
    public const uint RaidBuffAddCoin = 1u;               // 0x01 指挥官支援[1]: 洛莎·尤尔根《权宜之计》(0s 瞬发, 复活币上限 +3)
    public const uint RaidBuffAddDamage = 2u;             // 0x02 指挥官支援[2]: 弹药专家弗洛《悲壮的一步》(30s 伤害 +20%)
    public const uint RaidBuffInvincible = 3u;            // 0x03 指挥官支援[3]: 伊列娜《天界之祈愿》(10s 无敌状态)
    public const uint RaidBuffCampTeleport = 4u;          // 0x04 指挥官支援[4]: 朱维尼尔《确保退路》(0s 瞬发, 免惩罚撤回主营地, 无法阻止侵蚀)
    public const uint BuffSparazziDragonImmune = 5u;      // 0x05 邪龙免疫 (720s)
    public const uint BuffSkasaDragonImmune = 6u;         // 0x06 冰龙免疫 (720s)
    public const uint BuffHismaDragonImmune = 7u;         // 0x07 狂龙免疫 (720s)
    public const uint BuffSparazziDragonDamage = 8u;      // 0x08 邪龙增伤 (360s)
    public const uint BuffSkasaDragonDamage = 9u;         // 0x09 冰龙增伤 (360s)
    public const uint BuffHismaDragonDamage = 10u;        // 0x0A 狂龙增伤 (360s)
    public const uint BuffAllDragonImmune = 11u;          // 0x0B 全龙免疫 (300s, 贤龙萨米尔)
    public const uint BuffAddDefense = 12u;               // 0x0C 防御力提升 (360s)
    public const uint BuffCooltimeReduce = 13u;           // 0x0D 冷却时间恢复速度 +10% (360s)
    public const uint BuffStackablePotion = 14u;          // 0x0E 药水补给 (0s 瞬发, 补满/增加恢复药水)
    public const uint BuffAddRandomRaidBuff = 15u;        // 0x0F 随机指挥官支援 (0s 瞬发)
    public const uint BuffHard6MSparazziImmune = 16u;     // 0x10 困难 6 分钟邪龙免疫 (360s)
    public const uint BuffHard6MSkasaImmune = 17u;        // 0x11 困难 6 分钟冰龙免疫 (360s)
    public const uint BuffHard6MHismaImmune = 18u;        // 0x12 困难 6 分钟狂龙免疫 (360s)
    public const uint BuffHard4MSparazziImmune = 19u;     // 0x13 困难 4 分钟邪龙免疫 (240s)
    public const uint BuffHard4MSkasaImmune = 20u;        // 0x14 困难 4 分钟冰龙免疫 (240s)
    public const uint BuffHard4MHismaImmune = 21u;        // 0x15 困难 4 分钟狂龙免疫 (240s)
    public const uint BuffHardStrongSparazziDamage = 22u; // 0x16 困难强效邪龙增伤 (360s)
    public const uint BuffHardStrongSkasaDamage = 23u;    // 0x17 困难强效冰龙增伤 (360s)
    public const uint BuffHardStrongHismaDamage = 24u;    // 0x18 困难强效狂龙增伤 (360s)

    public static uint BuffDurationSeconds(uint buffId) => buffId switch
    {
        RaidBuffAllImmune => 60u,
        RaidBuffAddCoin => 0u,
        RaidBuffAddDamage => 30u,
        RaidBuffInvincible => 10u,
        RaidBuffCampTeleport => 0u,
        BuffSparazziDragonImmune or BuffSkasaDragonImmune or BuffHismaDragonImmune => 720u,
        BuffSparazziDragonDamage or BuffSkasaDragonDamage or BuffHismaDragonDamage => 360u,
        BuffAllDragonImmune => 300u,
        BuffAddDefense or BuffCooltimeReduce => 360u,
        BuffStackablePotion or BuffAddRandomRaidBuff => 0u,
        BuffHard6MSparazziImmune or BuffHard6MSkasaImmune or BuffHard6MHismaImmune => 360u,
        BuffHard4MSparazziImmune or BuffHard4MSkasaImmune or BuffHard4MHismaImmune => 240u,
        BuffHardStrongSparazziDamage or BuffHardStrongSkasaDamage or BuffHardStrongHismaDamage => 360u,
        _ => 0u
    };

    // 共享攻坚与竞拍 C2S Opcode
    public const ushort EntryCostOpcode = LocalRaidPackets.EntryCostOpcode;                  // 650
    public const ushort EndingMovieOpcode = 651;
    public const ushort SkipEndingMovieNoticeOpcode = 586;
    public const ushort SelectRewardCardOpcode = LocalRaidPackets.SelectRewardCardOpcode;    // 652
    public const ushort SymbolRequestOpcode = LocalRaidPackets.SymbolRequestOpcode;          // 654
    public const ushort CreateOpcode = LocalRaidPackets.CreateOpcode;                        // 656
    public const ushort LeaveOpcode = LocalRaidPackets.LeaveOpcode;                          // 657
    public const ushort StartOpcode = LocalRaidPackets.StartOpcode;                          // 658
    public const ushort WaitingOpcode = LocalRaidPackets.WaitingOpcode;                      // 659
    public const ushort RejoinOpcode = LocalRaidPackets.RejoinOpcode;                        // 660
    public const ushort ManagerOpcode = LocalRaidPackets.ManagerOpcode;                      // 661
    public const ushort UpdateOpcode = LocalRaidPackets.ModifyRequestOpcode;                 // 662
    public const ushort SearchOpcode = LocalRaidPackets.SearchOpcode;                        // 825
    public const ushort RequestRaidInfoOpcode = 1353;                                        // 0x549 (5B, no 13B header)
    public const ushort LeaderTargetMarkOpcode = LocalRaidPackets.PreyTargetOpcode;          // 1634
    public const ushort BiddingBidOpcode = LocalRaidBiddingPackets.BidOpcode;                // 1901
    public const ushort DungeonDirectMoveOpcode = 2061;                                      // 0x80D (45B, skip 13B)

    // 巴卡尔专属 C2S Opcode (7 个)
    public const ushort DungeonOrCombatSyncOpcode = 2069;  // 0x815 (39B, skip 13B)
    public const ushort MonsterHpReportOpcode = 2070;      // 0x816 (23B, skip 13B)
    public const ushort UseBuffOrItemOpcode = 2071;        // 0x817 (17B, skip 13B)
    public const ushort BakalFinishLoadingOpcode = 2072;   // 0x818 (0B, no 13B header)
    public const ushort RetreatOrBaseMoveOpcode = 2073;    // 0x819 (17B, skip 13B)
    public const ushort VoteRequestOrCastOpcode = 2088;    // 0x828 (18B, skip 13B)
    public const ushort RefreshQueryOpcode = 2120;         // 0x848 (1B, no 13B header)

    // 共享 S2C Notice Opcode
    public const ushort SymbolsNoticeOpcode = LocalRaidStagePackets.SymbolsOpcode;               // 570
    public const ushort ParticipationNoticeOpcode = LocalRaidStagePackets.ParticipationOpcode;   // 571
    public const ushort DungeonStatesNoticeOpcode = LocalRaidStagePackets.DungeonStatesOpcode;   // 572
    public const ushort DungeonStateNoticeOpcode = LocalRaidStagePackets.DungeonStateOpcode;     // 573
    public const ushort StateNoticeOpcode = LocalRaidPackets.StateOpcode;                        // 574
    public const ushort MessageNoticeOpcode = LocalRaidStagePackets.MessageOpcode;               // 575
    public const ushort MemberStateNoticeOpcode = 576;                                           // 576 (0x240, 3B: U16 uid + U8 state; DNF.exe 0x39a7f20)
    public const ushort RaidListNoticeOpcode = LocalRaidPackets.ListOpcode;                      // 577

    public const byte MemberStateDisconnected = 0;
    public const byte MemberStateConnected = 1;
    public const ushort RaidChangedNoticeOpcode = LocalRaidPackets.ModifyOpcode;                 // 578
    public const ushort PrepareNoticeOpcode = LocalRaidPackets.PrepareOpcode;                    // 581
    public const ushort TimerNoticeOpcode = LocalRaidStagePackets.TimerOpcode;                   // 583
    public const ushort RemainingNoticeOpcode = LocalRaidStagePackets.RemainingOpcode;           // 584
    public const ushort CostInfoNoticeOpcode = LocalRaidPackets.CostInfoOpcode;                  // 585
    public const ushort RewardCardsNoticeOpcode = LocalRaidStagePackets.RewardListOpcode;        // 587
    public const ushort ResultNoticeOpcode = LocalRaidStagePackets.ResultOpcode;                 // 588
    public const ushort WaitingListNoticeOpcode = LocalRaidPackets.WaitingListOpcode;            // 742
    public const ushort SearchResultsNoticeOpcode = LocalRaidPackets.SearchResultsOpcode;        // 743
    public const ushort SearchReadyNoticeOpcode = LocalRaidPackets.SearchReadyOpcode;            // 1220
    public const ushort LeaderTargetNoticeOpcode = LocalRaidPackets.PreyNoticeOpcode;            // 1583
    public const ushort BiddingStartNoticeOpcode = LocalRaidBiddingPackets.StartOpcode;          // 2067
    public const ushort BiddingItemsNoticeOpcode = LocalRaidBiddingPackets.ItemsOpcode;          // 2068
    public const ushort BiddingJoinStateNoticeOpcode = LocalRaidBiddingPackets.JoinStateOpcode;  // 2069

    // 巴卡尔专属 S2C Notice Opcode (11 个)
    public const ushort PartyInfoNoticeOpcode = 2293;             // 0x8F5 (U8 + count*172B)
    public const ushort MonsterInfoNoticeOpcode = 2294;           // 0x8F6 (U8 + count*19B)
    public const ushort ConsumableAndBuffSyncNoticeOpcode = 2296; // 0x8F8 (13B)
    public const ushort BattleLogNoticeOpcode = 2297;             // 0x8F9 (18B)
    public const ushort MapNodeVisualEventNoticeOpcode = 2298;    // 0x8FA (12B)
    public const ushort PotionLimitNoticeOpcode = 2299;           // 0x8FB (4B, 单角色剩余受限恢复药水次数; DNF.exe 0x11f5130)
    public const ushort ReviveCoinUsedNoticeOpcode = PotionLimitNoticeOpcode; // 兼容旧命名别名
    public const ushort CombatReportRequestOpcode = 2068;         // 0x814 (121B, 单向无 ACK)
    public const ushort CombatReportResultNoticeOpcode = 2308;    // 0x904 (1296B = 12 * 108B)
    public const ushort RaidFlag3F0NoticeOpcode = 2309;           // 0x905 (1B)
    public const ushort ClearStageCacheNoticeOpcode = 2310;       // 0x906 (1B)
    public const ushort VoteOpenNoticeOpcode = 2351;              // 0x92F (181B, 13B zero pad)
    public const ushort VoteUpdateNoticeOpcode = 2352;            // 0x930 (181B, 13B zero pad)
    public const ushort ForceCleanupNoticeOpcode = 2353;          // 0x931 (0B)

    // 精确字节尺寸常量
    public const int EmbeddedHeaderBytes = 13;
    public const int RewardCardBaseBytes = 16;
    public const int RewardCardTailBytes = 21;       // 0x15
    public const int RewardCardBytes = 37;           // 16 + 21
    public const int ResultNoticeBytes = 10;
    public const int WaitingListRowBytes = 64;       // 0x40
    public const int BiddingItemHeaderBytes = 12;    // U32 + U32 + 4*U8
    public const int BiddingItemCoreBytes = 188;     // 0xBC
    public const int PartyInfoRecordBytes = 172;     // 0xAC
    public const int PartyBuffSlotCount = 20;
    public const int MonsterInfoRecordBytes = 19;    // 0x13
    public const int ConsumableSyncBytes = 13;       // 0x0D
    public const int BattleLogBytes = 18;            // 0x12
    public const int MapNodeVisualEventBytes = 12;   // 0x0C
    public const int ReviveCoinUsedBytes = 4;
    public const int CombatReportStatCount = 12;
    public const int CombatReportSlotCount = 12;
    public const int CombatReportRowBytes = 108;     // 0x6C = 4 + 8 + 12*8
    public const int CombatReportNoticeBytes = 1296; // 0x510 = 12 * 108
    public const int VoteNoticeBytes = 181;          // 0xB5 = 13 + 4 + 4 + 20*8
    public const int VoteSlotCount = 20;

    public const int C1353WireBytes = 5;
    public const int C2061WireBytes = 45;
    public const int C2068WireBytes = 121;
    public const int C2069WireBytes = 39;
    public const int C2070WireBytes = 23;
    public const int C2071WireBytes = 17;
    public const int C2072WireBytes = 0;
    public const int C2073WireBytes = 17;
    public const int C2088WireBytes = 18;
    public const int C2120WireBytes = 1;

    private const int MaxAesZeroPadBytes = 16;
    private static readonly byte[] ZeroRewardCardTail = new byte[RewardCardTailBytes];
    private static readonly byte[] ZeroEmbeddedHeader = new byte[EmbeddedHeaderBytes];

    /// <summary>
    /// 供主协调器统一注册到 <see cref="Client110PacketCodec"/> 的全部巴卡尔与共享攻坚 C2S 零填充修剪表。
    /// </summary>
    public static readonly Client110BakalC2SPaddingSpec[] KnownC2SPaddingSpecs =
    [
        FixedSpec(EntryCostOpcode, 1, hasEmbedded13ByteHeader: false),
        FixedSpec(EndingMovieOpcode, 1, hasEmbedded13ByteHeader: false),
        FixedSpec(SelectRewardCardOpcode, 2, hasEmbedded13ByteHeader: false),
        FixedSpec(SymbolRequestOpcode, 9, hasEmbedded13ByteHeader: false),
        new(CreateOpcode, null, HasEmbedded13ByteHeader: false, TryCreate110Length),
        FixedSpec(LeaveOpcode, 2, hasEmbedded13ByteHeader: false),
        FixedSpec(StartOpcode, 0, hasEmbedded13ByteHeader: false),
        FixedSpec(WaitingOpcode, 2, hasEmbedded13ByteHeader: false),
        FixedSpec(RejoinOpcode, 4, hasEmbedded13ByteHeader: false),
        FixedSpec(ManagerOpcode, 12, hasEmbedded13ByteHeader: false),
        new(UpdateOpcode, null, HasEmbedded13ByteHeader: false, TryUpdate110Length),
        new(SearchOpcode, null, HasEmbedded13ByteHeader: false, TrySearchLength),
        FixedSpec(RequestRaidInfoOpcode, C1353WireBytes, hasEmbedded13ByteHeader: false),
        FixedSpec(LeaderTargetMarkOpcode, 12, hasEmbedded13ByteHeader: false),
        FixedSpec(BiddingBidOpcode, 5, hasEmbedded13ByteHeader: false),
        FixedSpec(DungeonDirectMoveOpcode, C2061WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(CombatReportRequestOpcode, C2068WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(DungeonOrCombatSyncOpcode, C2069WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(MonsterHpReportOpcode, C2070WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(UseBuffOrItemOpcode, C2071WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(BakalFinishLoadingOpcode, C2072WireBytes, hasEmbedded13ByteHeader: false),
        FixedSpec(RetreatOrBaseMoveOpcode, C2073WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(VoteRequestOrCastOpcode, C2088WireBytes, hasEmbedded13ByteHeader: true),
        FixedSpec(RefreshQueryOpcode, C2120WireBytes, hasEmbedded13ByteHeader: false)
    ];

    public static int? TryResolveC2SPaddingLength(ushort opcode, ReadOnlySpan<byte> decryptedBody)
    {
        for (int i = 0; i < KnownC2SPaddingSpecs.Length; i++)
        {
            var spec = KnownC2SPaddingSpecs[i];
            if (spec.Opcode == opcode)
                return spec.LengthResolver(decryptedBody);
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // C2S 逻辑长度解析（用于 Client110PacketCodec AES 零填充修剪）
    // -------------------------------------------------------------------------

    public static int? TryCreate110Length(ReadOnlySpan<byte> body)
    {
        if (TryDynamicStringLength(body, 1, LocalRaidPackets.MaximumTextBytes) is not int strEnd)
            return null;
        int total = strEnd + 5; // 5 x U8: single, hard, singleSubtype, recruitRoles, modeRadioOrHardFlag
        return total <= body.Length ? total : null;
    }

    public static int? TryUpdate110Length(ReadOnlySpan<byte> body)
    {
        if (TryDynamicStringLength(body, 1, LocalRaidPackets.MaximumTextBytes) is not int strEnd)
            return null;
        int total = strEnd + 2; // 2 x U8: optionRaw, modeRadioOrHardFlag
        return total <= body.Length ? total : null;
    }

    public static int? TrySearchLength(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0)
            return null;
        return body[0] switch
        {
            1 => 1,
            0 => TryDynamicStringLength(body, 13, LocalRaidPackets.MaximumTextBytes),
            _ => null
        };
    }

    // -------------------------------------------------------------------------
    // 共享攻坚与竞拍 C2S 解码（含 DIFF-01 与 AES 零填充容忍）
    // -------------------------------------------------------------------------

    // DIFF-01: C656 (0x3da1992..0x3da1a4d): U8(raidType) + WStringBlock(max 255) + 5*U8
    public static Client110RaidCreateRequest ReadCreate110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 10 || body.Length > WireRules.MaximumFrameBytes)
            throw new ProtocolException("110CN Raid656 requires its complete bounded body (+1B tail)");
        var reader = new PacketReader(body);
        byte raidType = reader.U8();
        byte[] title = reader.Block(LocalRaidPackets.MaximumTextBytes).ToArray();
        byte singleRaw = reader.U8();
        byte hardRaw = reader.U8();
        byte singleSubtypeRaw = reader.U8();
        byte recruitRolesRaw = reader.U8();
        byte modeRadioOrHardFlag = reader.U8();
        EnsureEndOrZeroPadding(ref reader, "110CN Raid656");
        return new(raidType, title, singleRaw, hardRaw, singleSubtypeRaw, recruitRolesRaw, modeRadioOrHardFlag);
    }

    // DIFF-01: C662 (0x3da0327..0x3da03a3): U8(raidType) + WStringBlock(max 255) + U8(optionRaw) + U8(modeRadioOrHardFlag)
    public static Client110RaidUpdateRequest ReadUpdate110(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7 || body.Length > WireRules.MaximumFrameBytes)
            throw new ProtocolException("110CN Raid662 requires its complete bounded body (+1B tail)");
        var reader = new PacketReader(body);
        byte raidType = reader.U8();
        byte[] title = reader.Block(LocalRaidPackets.MaximumTextBytes).ToArray();
        byte optionRaw = reader.U8();
        byte modeRadioOrHardFlag = reader.U8();
        EnsureEndOrZeroPadding(ref reader, "110CN Raid662");
        return new(raidType, title, optionRaw, modeRadioOrHardFlag);
    }

    public static byte ReadEntryCost(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadEntryCost(TrimTrailingZeroPadding(body, 1, "Raid650"));

    public static byte ReadEndingMovie(ReadOnlySpan<byte> body)
        => TrimTrailingZeroPadding(body, 1, "Raid651")[0];

    public static LocalRaidSelectRewardCardRequest ReadSelectRewardCard(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadSelectRewardCard(TrimTrailingZeroPadding(body, 2, "Raid652"));

    public static LocalRaidSymbolRequest ReadSymbol(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadSymbol(TrimTrailingZeroPadding(body, 9, "Raid654"));

    public static ushort ReadLeave(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadLeave(TrimTrailingZeroPadding(body, 2, "Raid657"));

    public static void ReadStart(ReadOnlySpan<byte> body)
    {
        if (body.Length > 0 && (body.Length >= MaxAesZeroPadBytes || body.IndexOfAnyExcept((byte)0) >= 0))
            throw new ProtocolException("Raid658 expects an empty decoded body");
    }

    public static LocalRaidWaitingRequest ReadWaiting(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadWaiting(TrimTrailingZeroPadding(body, 2, "Raid659"));

    public static uint ReadRejoin(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadRejoin(TrimTrailingZeroPadding(body, 4, "Raid660"));

    public static LocalRaidManagerRequest ReadManager(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadManager(TrimTrailingZeroPadding(body, 12, "Raid661"));

    public static LocalRaidSearchRequest ReadSearch(ReadOnlySpan<byte> body)
    {
        if (TrySearchLength(body) is not int logical)
            throw new ProtocolException("Raid825 search payload is truncated or invalid");
        return LocalRaidPackets.ReadSearch(TrimTrailingZeroPadding(body, logical, "Raid825"));
    }

    public static LocalRaidPreyTargetRequest ReadLeaderTargetMark(ReadOnlySpan<byte> body)
        => LocalRaidPackets.ReadPreyTarget(TrimTrailingZeroPadding(body, 12, "Raid1634"));

    public static LocalRaidBiddingBidRequest ReadBid(ReadOnlySpan<byte> body)
        => LocalRaidBiddingPackets.ReadBid(TrimTrailingZeroPadding(body, 5, "Raid1901"));

    // C1353 (0x39a8190 -> 0x39a8454): 5B = U8(mode) + U32(raidId)
    public static Client110RaidInfoQueryRequest ReadRequestRaidInfo(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C1353WireBytes, "Raid1353");
        var reader = new PacketReader(slice);
        byte mode = reader.U8();
        uint raidId = reader.U32();
        reader.End();
        return new(mode, raidId);
    }

    // C2061 (0x58efb00): 45B = Bytes[13] uninit + I32(dungeonId) + U32(difficulty) + 6*I32(startRoomX, startRoomY, spawnX, spawnY, paramA, paramB)
    public static Client110DungeonDirectMoveRequest ReadDungeonDirectMove(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2061WireBytes, "DungeonDirectMove2061");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes); // 跳过 13B 未初始化基类包头
        int dungeonId = unchecked((int)reader.U32());
        uint difficulty = reader.U32();
        int startRoomX = unchecked((int)reader.U32());
        int startRoomY = unchecked((int)reader.U32());
        int spawnPixelX = unchecked((int)reader.U32());
        int spawnPixelY = unchecked((int)reader.U32());
        int spawnParamA = unchecked((int)reader.U32());
        int spawnParamB = unchecked((int)reader.U32());
        reader.End();
        return new(dungeonId, difficulty, startRoomX, startRoomY, spawnPixelX, spawnPixelY, spawnParamA, spawnParamB);
    }

    // -------------------------------------------------------------------------
    // 巴卡尔专属 7 个 C2S 解码（DIFF-05：带结构体载荷的跳过 13B 未初始化包头，C2072/C2120 无哑头）
    // -------------------------------------------------------------------------

    // C2069 (0x11fcf20): 39B = Bytes[13] uninit + U32 + U32 + U8 + U32 + U8 + 6*U16
    public static Client110BakalDungeonSyncRequest ReadDungeonOrCombatSync(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2069WireBytes, "BakalC2069");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes); // 必须跳过未初始化栈垃圾，严禁校验
        uint param0 = reader.U32();
        uint param1 = reader.U32();
        byte const1 = reader.U8();
        uint constFF000000 = reader.U32();
        byte constFF = reader.U8();
        ushort arg3 = reader.U16();
        ushort arg4 = reader.U16();
        ushort constFFFF = reader.U16();
        ushort arg5 = reader.U16();
        ushort arg6 = reader.U16();
        ushort const0000 = reader.U16();
        reader.End();
        byte[] rawRoomExtension = slice.Slice(EmbeddedHeaderBytes + 8, Client110DungeonPackets.RoomExtensionBytes).ToArray();
        return new(param0, param1, const1, constFF000000, constFF, arg3, arg4, constFFFF, arg5, arg6, const0000, rawRoomExtension);
    }

    // C2070 (0x11fcfd0): 23B = Bytes[13] uninit + U8(flag) + U32(locationId) + U32(hpPer10000) + U8(const4)
    public static Client110BakalMonsterHpReportRequest ReadMonsterHpReport(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2070WireBytes, "BakalC2070");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes);
        byte flagByte = reader.U8();
        uint locationId = reader.U32();
        uint hpPer10000 = reader.U32();
        byte const4 = reader.U8();
        reader.End();
        return new(flagByte, locationId, hpPer10000, const4);
    }

    // C2071 (0x11fd870): 17B = Bytes[13] uninit + U32(bakalBuffOrItemId)
    public static Client110BakalUseBuffRequest ReadUseBuffOrItem(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2071WireBytes, "BakalC2071");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes);
        uint buffOrItemId = reader.U32();
        reader.End();
        return new(buffOrItemId);
    }

    // C2072 (0x58c8e43 / 0x58e97a4): 0B 空包体（兼容全 0 分组填充块）
    public static void ReadBakalFinishLoading(ReadOnlySpan<byte> body)
    {
        if (body.Length > 0 && (body.Length > MaxAesZeroPadBytes || body.IndexOfAnyExcept((byte)0) >= 0))
            throw new ProtocolException("BakalC2072 expects an empty decoded body");
    }

    // C2073 (0x11f9530): 17B = Bytes[13] uninit + U32(targetBaseId ∈ {2,3,4})
    public static Client110BakalRetreatRequest ReadRetreatOrBaseMove(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2073WireBytes, "BakalC2073");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes);
        uint targetBaseId = reader.U32();
        reader.End();
        return new(targetBaseId);
    }

    // C2088 (0x11fa900 / 0x994380): 18B = Bytes[13] uninit + U8(actionOrChoice) + U32(voteId)
    public static Client110BakalVoteRequest ReadVoteRequestOrCast(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2088WireBytes, "BakalC2088");
        var reader = new PacketReader(slice);
        reader.Raw(EmbeddedHeaderBytes);
        byte actionOrChoice = reader.U8();
        uint voteId = reader.U32();
        reader.End();
        return new(actionOrChoice, voteId);
    }

    // C2120 (0x39b95e0): 1B = U8(flag), 无 13B 哑头
    public static Client110BakalRefreshQueryRequest ReadRefreshQuery(ReadOnlySpan<byte> body)
    {
        var slice = TrimTrailingZeroPadding(body, C2120WireBytes, "BakalC2120");
        var reader = new PacketReader(slice);
        byte flag = reader.U8();
        reader.End();
        return new(flag);
    }

    // -------------------------------------------------------------------------
    // ACK 响应编码（共享攻坚 + 竞拍 + C2071/C2073）
    // -------------------------------------------------------------------------

    public static byte[] AckAccepted() => LocalRaidPackets.Accepted();
    public static byte[] AckRejected(ushort error) => LocalRaidPackets.Rejected(error);
    public static byte[] Ack656CreateAccepted(uint raidId) => LocalRaidPackets.CreateAccepted(raidId);
    public static byte[] Ack657LeaveAccepted(byte notificationRaw = 0) => LocalRaidPackets.LeaveAccepted(notificationRaw);
    public static byte[] Ack658StartRejected(ushort error, IReadOnlyList<uint>? details = null)
        => LocalRaidPackets.StartRejected(error, details);
    public static byte[] Ack1901BidAccepted(LocalRaidBiddingBidView bid) => LocalRaidBiddingPackets.BidAccepted(bid);
    public static byte[] Ack1901BidRejected(ushort error) => LocalRaidBiddingPackets.BidRejected(error);
    public static byte[] Ack2061DirectMoveAccepted() => [1];
    public static byte[] Ack2061DirectMoveRejected(ushort error) => LocalRaidPackets.Rejected(error);
    public static byte[] Ack2071UseBuffAccepted() => [1];
    public static byte[] Ack2071UseBuffRejected(ushort error) => LocalRaidPackets.Rejected(error);
    public static byte[] Ack2072FinishLoadingAccepted() => [1];
    public static byte[] Ack2073RetreatAccepted() => [1];
    public static byte[] Ack2073RetreatRejected(ushort error) => LocalRaidPackets.Rejected(error);

    // -------------------------------------------------------------------------
    // DIFF-02: 110CN 攻坚队列表与变更（N577 / N578 / N743，每个 RaidMember 末尾 +1B RawC4）
    // -------------------------------------------------------------------------

    // N577 (0x39a7840): U32(count) + count * (RaidMetadata110 + U8(listRaw110))
    public static byte[] RaidList110(IReadOnlyList<Client110RaidListRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var writer = new PacketWriter().U32(checked((uint)rows.Count));
        foreach (var row in rows)
        {
            WriteMetadata110(writer, row.Metadata);
            writer.U8(row.ListRaw110);
        }
        return writer.Bytes();
    }

    // N578 action=0 (0x39a8190): U32(id) + U32(0) + Metadata110 + U8(count) + count*Member110
    public static byte[] RaidChanged110Created(Client110RaidMetadataView raid, IReadOnlyList<Client110RaidMemberView> members)
    {
        ArgumentNullException.ThrowIfNull(raid);
        ArgumentNullException.ThrowIfNull(members);
        var writer = new PacketWriter().U32(raid.Id).U32(0);
        WriteMetadata110(writer, raid);
        WriteMembers110(writer, members);
        return writer.Bytes();
    }

    // N578 action=1: U32(id) + U32(1)
    public static byte[] RaidChanged110Removed(uint raidId)
        => new PacketWriter(8).U32(raidId).U32(1).Bytes();

    // N578 action=2: U32(id) + U32(2) + Metadata110
    public static byte[] RaidChanged110Metadata(Client110RaidMetadataView raid)
    {
        ArgumentNullException.ThrowIfNull(raid);
        var writer = new PacketWriter().U32(raid.Id).U32(2);
        WriteMetadata110(writer, raid);
        return writer.Bytes();
    }

    // N578 action=3: U32(id) + U32(3) + U8(count) + count*Member110
    public static byte[] RaidChanged110Members(uint raidId, IReadOnlyList<Client110RaidMemberView> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var writer = new PacketWriter().U32(raidId).U32(3);
        WriteMembers110(writer, members);
        return writer.Bytes();
    }

    // N578 action=4: U32(id) + U32(4) + 8*U8 (与 100 级完全一致)
    public static byte[] RaidChanged110Status(uint raidId, LocalRaidStatusTail state)
        => LocalRaidPackets.StatusChanged(raidId, state);

    // N743 (0x39a9040): U32(total) + U32(max) + U32(count) + count * (Metadata110 + U8(memberCount) + memberCount*(U8+U32))
    public static byte[] SearchResult110(uint total, IReadOnlyList<Client110RaidListRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > 33 || rows.Count > total)
            throw new ProtocolException("110CN raid search page exceeds the native result window");
        var writer = new PacketWriter().U32(total).U32(total).U32(checked((uint)rows.Count));
        foreach (var row in rows)
        {
            WriteMetadata110(writer, row.Metadata);
            writer.U8(row.ListRaw110);
            for (int i = 0; i < row.ListRaw110; i++)
                writer.U8(0).U32(0);
        }
        return writer.Bytes();
    }

    // -------------------------------------------------------------------------
    // 无差异共享 Notice（N570..N575, N581, N583..N585, N742, N1220, N1583, N2067, N2069）
    // -------------------------------------------------------------------------

    public static byte[] Symbols(IReadOnlyList<LocalRaidPairView> rows) => LocalRaidStagePackets.Symbols(rows);
    public static byte[] Participation(IReadOnlyList<LocalRaidDungeonParticipationView> rows) => LocalRaidStagePackets.Participation(rows);
    public static byte[] DungeonStates(byte prefixRaw, IReadOnlyList<LocalRaidDungeonStateView> rows, uint tailRaw250 = 0)
        => LocalRaidStagePackets.DungeonStates(prefixRaw, rows, tailRaw250);
    public static byte[] DungeonState(uint dungeonId, byte stateRaw, byte unusedRaw = 0)
        => LocalRaidStagePackets.DungeonState(dungeonId, unusedRaw, stateRaw);
    public static byte[] State(byte stateRaw, sbyte substateRaw) => LocalRaidPackets.State(stateRaw, substateRaw);
    public static byte[] Message(byte prefixRaw, ReadOnlySpan<byte> encodedText) => LocalRaidStagePackets.Message(prefixRaw, encodedText);
    /// <summary>N576 (ENUM_NOTIPACKET_RAID_MEMBER_STATE, DNF.exe 0x39a7f20): 3B = U16(memberUid) + U8(state, 0=掉线, 1=重连)。</summary>
    public static byte[] RaidMemberStateN576(ushort memberUid, byte state)
        => new PacketWriter(3).U16(memberUid).U8(state).Bytes();
    public static byte[] Prepare() => LocalRaidPackets.Prepare();
    public static byte[] Timer(sbyte keyKindRaw, uint keyIndexRaw, uint valueRawA, uint valueRawB)
        => LocalRaidStagePackets.Timer(keyKindRaw, keyIndexRaw, valueRawA, valueRawB);
    public static byte[] Remaining(byte keyRaw, uint remainingSeconds) => LocalRaidStagePackets.Remaining(keyRaw, remainingSeconds);
    public static byte[] Costs(IReadOnlyList<LocalRaidCostRow> rows) => LocalRaidPackets.Costs(rows);
    public static byte[] SearchReady(byte raw = 0) => [raw];
    public static byte[] LeaderTargetNotice(uint actionRaw, uint partySlotRaw, uint locationId)
        => LocalRaidPackets.PreyTargetNotice(actionRaw, partySlotRaw, locationId);

    // N742 (0x39a94a0): U32(count) + count * Bytes[64]
    public static byte[] WaitingList(IReadOnlyList<byte[]>? entries = null)
    {
        if (entries is null || entries.Count == 0)
            return new PacketWriter(4).U32(0).Bytes();
        var writer = new PacketWriter(4 + entries.Count * WaitingListRowBytes).U32(checked((uint)entries.Count));
        foreach (var entry in entries)
        {
            if (entry is null || entry.Length != WaitingListRowBytes)
                throw new ProtocolException("N742 waiting list row must be exactly 64 bytes");
            writer.Raw(entry);
        }
        return writer.Bytes();
    }

    public static byte[] BiddingStart(LocalRaidBiddingStartView lot) => LocalRaidBiddingPackets.Start(lot);
    public static byte[] BiddingJoinState(IReadOnlyList<LocalRaidBiddingJoinView> members) => LocalRaidBiddingPackets.JoinState(members);

    // -------------------------------------------------------------------------
    // DIFF-03: N587 (每张奖励卡 37B = 16B + 21B) 与 N588 (严格 10B)
    // -------------------------------------------------------------------------

    // N587 (0x39ab510 主路径，巴卡尔 RaidType==8 走此路径)
    public static byte[] RewardCards110(byte rewardKindRaw, IReadOnlyList<Client110RaidRewardPlayerView> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        RequireU8Count(players.Count, "N587 player count");
        var writer = new PacketWriter(WireRules.MaximumFrameBytes - 16)
            .U8(rewardKindRaw)
            .U8((byte)players.Count);

        foreach (var player in players)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(player.Cards);
            RequireU8Count(player.Cards.Count, "N587 card count");

            writer.U16(player.MemberUid).U8(player.SlotRaw);
            WriteTextBlock(writer, player.NameBytes, LocalRaidPackets.MaximumTextBytes);
            writer.U8(player.FlagRaw).U8((byte)player.Cards.Count);

            foreach (var card in player.Cards)
            {
                ArgumentNullException.ThrowIfNull(card);
                ReadOnlySpan<byte> tail21 = card.CustomOptionGrowthBlock21 is null
                    ? ZeroRewardCardTail
                    : card.CustomOptionGrowthBlock21;
                if (tail21.Length != RewardCardTailBytes)
                    throw new ProtocolException($"110CN N587 reward card tail must be exactly {RewardCardTailBytes} bytes");

                writer
                    .U8(card.CardTypeRaw)     // +0 (1B)
                    .U32(card.ItemId)         // +1..+4 (4B)
                    .U16(card.Count)          // +5..+6 (2B)
                    .U8(card.IsGoldRaw)       // +7 (1B)
                    .U32(card.Param1Raw)      // +8..+11 (4B)
                    .U32(card.Param2Raw)      // +12..+15 (4B)
                    .Raw(tail21);             // +16..+36 (21B) => 合计严格 37B
            }
        }
        return writer.Bytes();
    }

    // N588 (0x39a9bb0): 严格 10B = U8(resultKind) + U8(phaseIndex) + U32(clearSeconds) + U16(raw0) + U8(raw1) + U8(raw2)
    public static byte[] Result110(
        byte resultKindRaw,
        byte phaseIndexRaw,
        uint clearSeconds,
        ushort raw0 = 0,
        byte raw1 = 0,
        byte raw2 = 0)
        => LocalRaidStagePackets.Result(resultKindRaw, phaseIndexRaw, clearSeconds, raw0, raw1, raw2);

    // Bakal 110CN: N574 state 2 resets the result map (0x1439ad6e7 -> 0x14381074d).
    // N588 success phase 2 skips both banner branches (0x1439aa712..71d) but writes
    // the result at 0x1439aaf37. The reward window reads seconds at 0x1412143ee.
    public static byte[] RewardWindowResult110(uint clearSeconds)
        => Result110(LocalRaidStagePackets.ResultSuccess, phaseIndexRaw: 2, clearSeconds: clearSeconds);

    // -------------------------------------------------------------------------
    // DIFF-04: N2068 (U32+U32+4*U8, 仅当 hasItemCore188 == 1 时紧跟 188B ItemCore)
    // -------------------------------------------------------------------------

    public static byte[] BiddingItems110(IReadOnlyList<Client110BiddingItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        RequireU8Count(items.Count, "N2068 auction item count");

        var writer = new PacketWriter(WireRules.MaximumFrameBytes - 16)
            .U32((uint)items.Count);

        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.TemplateId == 0 || item.Count == 0)
                throw new ProtocolException("110CN N2068 auction item requires positive templateId and count");

            writer
                .U32(item.TemplateId)            // +0x00
                .U32(item.Count)                 // +0x04
                .U8(item.Raw8BaseFlag)           // +0x08
                .U8(item.Flag34SpecialType)      // +0x09
                .U8(item.Flag30TierOrSpecial)    // +0x0a
                .U8(item.HasItemCore188);        // +0x0b

            if (item.HasItemCore188 == 1)
            {
                byte[] core = item.ItemCore188 ?? BuildDefaultBiddingItemCore188(item.TemplateId, item.Count);
                if (core.Length != BiddingItemCoreBytes)
                    throw new ProtocolException($"110CN N2068 conditional ItemCore must be exactly {BiddingItemCoreBytes} bytes");
                writer.Raw(core);                // +0x0c..+0xc7 (188B)
            }
            else if (item.ItemCore188 is { Length: > 0 })
            {
                throw new ProtocolException("110CN N2068 must not supply ItemCore188 bytes when hasItemCore188 != 1");
            }
        }
        return writer.Bytes();
    }

    /// <summary>
    /// 构造用于 N2068 (hasItemCore188 == 1) 的最小合法 188B 110CN Inven_Item 结构。
    /// </summary>
    public static byte[] BuildDefaultBiddingItemCore188(
        uint templateId,
        uint countOrQualitySeed = 1,
        ushort slot = 0,
        byte reinforcement = 0,
        ushort durability = 0,
        byte binding = 0)
    {
        if (templateId == 0)
            throw new ProtocolException("Bidding 188B ItemCore requires a positive templateId");
        var core = new byte[BiddingItemCoreBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(0, 2), slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2, 4), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6, 4), countOrQualitySeed);
        core[10] = reinforcement;
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11, 2), durability);
        core[13] = binding;
        return core;
    }

    // -------------------------------------------------------------------------
    // 巴卡尔专属 11 个 S2C Notice 编码
    // -------------------------------------------------------------------------

    // N2293 (0x11f4530): U8(count) + count * 172B (0xAC)
    public static byte[] BakalPartyInfoN2293(IReadOnlyList<Client110BakalPartyInfoView> parties)
    {
        ArgumentNullException.ThrowIfNull(parties);
        RequireU8Count(parties.Count, "N2293 party count");

        var writer = new PacketWriter(1 + parties.Count * PartyInfoRecordBytes)
            .U8((byte)parties.Count);

        foreach (var party in parties)
        {
            ArgumentNullException.ThrowIfNull(party);
            if (party.PartyIndex is < 1 or > 3)
                throw new ProtocolException("N2293 partyIndex must be 1 (Red), 2 (Yellow), or 3 (Green)");

            uint location = NormalizeMapLocation(party.CurrentLocation);
            writer
                .U32(party.PartyIndex)            // +0x00
                .U32(location)                    // +0x04
                .U32(party.PartyStateOrCooldown); // +0x08

            var slots = party.BuffSlots;
            if (slots is not null && slots.Count > PartyBuffSlotCount)
                throw new ProtocolException($"N2293 party buff slots cannot exceed {PartyBuffSlotCount}");

            for (int i = 0; i < PartyBuffSlotCount; i++)
            {
                if (slots is not null && i < slots.Count)
                    writer.U32(slots[i].BuffId).U32(slots[i].ExpireUnixSec);
                else
                    writer.U32(BuffIdNone).U32(0);
            }
        }
        return writer.Bytes();
    }

    // N2294 (0x11f41f0): U8(count) + count * 19B (0x13)
    public static byte[] BakalMonsterInfoN2294(IReadOnlyList<Client110BakalMonsterInfoView> monsters)
    {
        ArgumentNullException.ThrowIfNull(monsters);
        RequireU8Count(monsters.Count, "N2294 monster count");

        var writer = new PacketWriter(1 + monsters.Count * MonsterInfoRecordBytes)
            .U8((byte)monsters.Count);

        foreach (var m in monsters)
        {
            ArgumentNullException.ThrowIfNull(m);
            if (m.Location is < MapLocationMin or > MapLocationMax)
                throw new ProtocolException("N2294 monster location must be within 1..54");
            if (m.ObjectState > 3)
                throw new ProtocolException("N2294 monster objectState must be within 0..3");

            writer
                .U32(m.MonsterType)               // +0x00
                .U32(m.Location)                  // +0x04
                .U32(m.ObjectState)               // +0x08
                .U32(m.HpOrParam)                 // +0x0c
                .U8(unchecked((byte)m.AuxSigned0)) // +0x10
                .U8(unchecked((byte)m.AuxSigned1)) // +0x11
                .U8(unchecked((byte)m.AuxSigned2)); // +0x12
        }
        return writer.Bytes();
    }

    // N2296 (0x11f4060): 13B = 5*U8 + U32(activeBuffId) + U32(targetPartyIndex)
    public static byte[] BakalConsumableSyncN2296(Client110BakalConsumableSyncView sync)
    {
        ArgumentNullException.ThrowIfNull(sync);
        return new PacketWriter(ConsumableSyncBytes)
            .U8(sync.ItemCount0)
            .U8(sync.ItemCount1)
            .U8(sync.ItemCount2)
            .U8(sync.ItemCount3)
            .U8(sync.ItemCount4)
            .U32(sync.ActiveBuffId)
            .U32(sync.TargetPartyIndex)
            .Bytes();
    }

    // N2297 (0x11f4e10): 18B = U8(msgType) + U8(partyIconIndex) + 4*U32
    public static byte[] BakalBattleLogN2297(Client110BakalBattleLogView log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.MsgType is < 1 or > 3)
            throw new ProtocolException("N2297 msgType must be 1, 2, or 3");
        if (log.PartyIconIndex is < 1 or > 4)
            throw new ProtocolException("N2297 partyIconIndex must be 1..4");

        return new PacketWriter(BattleLogBytes)
            .U8(log.MsgType)
            .U8(log.PartyIconIndex)
            .U32(log.Param0)
            .U32(log.Param1BuffId1)
            .U32(log.Param2BuffId2)
            .U32(log.Reserved)
            .Bytes();
    }

    // N2298 (0x39a4c40 -> 0x11f3fc0 -> 0x11f25d0): 12B = U32(locationId) + U32(monsterOrEventType) + U32(reserved=0)
    // DNF.exe 0x11f3fc0 / 0x11f25d0 / 0x11ee3a6 实证：
    // - 仅在大地图战况板(window 0x28d)打开可见时执行；
    // - eventType 2/3/4(三龙事件) -> mode=1；eventType 12/13(暴龙/钢铁龙战车撞击营地) -> mode=2；
    // - mode=2 时强制将 locationId 映射为营地(11->53, 22->52, 51->54)，其它 locationId 越界落入 m_nodes[55](this+0xd18 成员虚表) 必现 0xC0000005 闪退！
    public static bool IsCampAttackVisualLocation(uint locationId)
        => locationId is 11u or 22u or 51u;

    public static byte[] BakalMapNodeVisualEventN2298(uint locationId, uint eventType, uint reserved = 0)
    {
        if (locationId is < MapLocationMin or > MapLocationMax)
            throw new ProtocolException("N2298 locationId must be within 1..54");
        if (eventType is 12u or 13u && !IsCampAttackVisualLocation(locationId))
            throw new ProtocolException($"N2298 camp-attack eventType={eventType} only permits camp-adjacent locations 11/22/51 (got {locationId})");
        return new PacketWriter(MapNodeVisualEventBytes)
            .U32(locationId)
            .U32(eventType)
            .U32(reserved)
            .Bytes();
    }

    // N2299 (0x11f5130): 4B = U32(remainingPotionCount)，对应单角色剩余恢复药水次数（上限来自 stackabledungeonlimit.etc [raid list] 8 10）
    public static byte[] BakalRemainingPotionCountN2299(uint remainingPotionCount)
        => new PacketWriter(ReviveCoinUsedBytes).U32(remainingPotionCount).Bytes();

    // 兼容旧方法名别名（语义已按 DNF.exe 0x11f5130 更正为单角色剩余药水次数）
    public static byte[] BakalReviveCoinUsedN2299(uint remainingPotionCount)
        => BakalRemainingPotionCountN2299(remainingPotionCount);

    // C2068 (0xb149f0): 121B = 13B 未初始化栈头 + I32(-1) + U32(dungeonOrMode) + U32(sub) + 12*U64(stats)
    public static Client110BakalCombatReportRequest ReadCombatReport2068(ReadOnlySpan<byte> body)
    {
        if (body.Length != C2068WireBytes)
            throw new ProtocolException($"C2068 combat report must be {C2068WireBytes} bytes");
        uint dungeonOrMode = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17, 4));
        uint subValue = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(21, 4));
        var stats = new ulong[CombatReportStatCount];
        for (int i = 0; i < CombatReportStatCount; i++)
            stats[i] = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(25 + i * 8, 8));
        return new(dungeonOrMode, subValue, stats);
    }

    // N2308 (0xb147c0): 固定 1296B (0x510) = 12 槽 * 108B (U32 charId + 8B 保留 + 12*U64 统计项)
    public static byte[] CombatReportResultN2308(IReadOnlyList<Client110BakalCombatReportEntryView> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        byte[] buffer = new byte[CombatReportNoticeBytes];
        int count = Math.Min(entries.Count, CombatReportSlotCount);
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i];
            int offset = i * CombatReportRowBytes;
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), entry.CharacterId);
            if (entry.Stats12 is { Length: > 0 } stats)
            {
                int statCount = Math.Min(stats.Length, CombatReportStatCount);
                for (int j = 0; j < statCount; j++)
                    BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(offset + 12 + j * 8, 8), stats[j]);
            }
        }
        return buffer;
    }

    // N2309 (0x39a52c0): 1B = U8(flag)
    public static byte[] RaidFlag3F0N2309(byte flag) => [flag];

    // N2310 (0x39ab4e0): 1B = U8(unused)
    public static byte[] ClearStageCacheN2310(byte unused = 0) => [unused];

    // DIFF-05: N2351 (0x39a51a0) & N2352 (0x39a5210): 181B (0xB5) = 13B 全 0 占位 + U32(voteId) + U32(voteStatus) + 20*{U16 uid, U16 0, U32 state}
    public static byte[] BakalVoteOpenN2351(Client110BakalVoteView vote) => BuildVotePacket181(vote);
    public static byte[] BakalVoteUpdateN2352(Client110BakalVoteView vote) => BuildVotePacket181(vote);

    // N2353 (0x39a4e30): 0B 空体，强制清理全部攻坚 UI 与巴卡尔状态
    public static byte[] ForceCleanupN2353() => [];

    // -------------------------------------------------------------------------
    // 内部编码/校验辅助方法
    // -------------------------------------------------------------------------

    private static byte[] BuildVotePacket181(Client110BakalVoteView vote)
    {
        ArgumentNullException.ThrowIfNull(vote);
        ArgumentNullException.ThrowIfNull(vote.MemberVotes);
        if (vote.VoteStatus > 2)
            throw new ProtocolException("N2351/N2352 voteStatus must be 0, 1, or 2");
        if (vote.MemberVotes.Count > VoteSlotCount)
            throw new ProtocolException($"N2351/N2352 member vote slots cannot exceed {VoteSlotCount}");

        var writer = new PacketWriter(VoteNoticeBytes)
            .Raw(ZeroEmbeddedHeader) // +0x00..+0x0c: 必须前置 13B 全 0 ST_PACKET_HEADER 占位
            .U32(vote.VoteId)        // +0x0d..+0x10
            .U32(vote.VoteStatus);   // +0x11..+0x14

        for (int i = 0; i < VoteSlotCount; i++)
        {
            if (i < vote.MemberVotes.Count)
            {
                var slot = vote.MemberVotes[i];
                if (slot.MemberVoteState > 3)
                    throw new ProtocolException("N2351/N2352 memberVoteState must be 0..3");
                writer.U16(slot.MemberUid).U16(0).U32(slot.MemberVoteState);
            }
            else
            {
                writer.U16(0).U16(0).U32(3);
            }
        }
        return writer.Bytes();
    }

    private static void WriteMetadata110(PacketWriter writer, Client110RaidMetadataView raid)
    {
        writer.U32(raid.Id);
        WriteTextBlock(writer, raid.TitleBytes, LocalRaidPackets.MaximumTextBytes);
        writer.U8(raid.RaidType).U8(raid.StateRaw).U8(raid.SubstateRaw).U32(raid.Raw40);
        var flags = raid.Flags;
        writer
            .U8(flags.SingleRaw).U8(flags.HardRaw).U8(flags.Raw13B).U8(flags.Raw13C)
            .U8(flags.Raw13D).U8(flags.Raw13E).U8(flags.Raw13F).U8(flags.Raw141)
            .U8(flags.RecruitRolesRaw).U8(flags.Raw145).U8(flags.Raw142).U8(flags.Raw146);
        WriteMember110(writer, raid.Leader);
    }

    private static void WriteMembers110(PacketWriter writer, IReadOnlyList<Client110RaidMemberView> members)
    {
        RequireU8Count(members.Count, "Raid110 member count");
        writer.U8((byte)members.Count);
        foreach (var member in members)
            WriteMember110(writer, member);
    }

    // DIFF-02: CNRDRaidManager::GetRaidMemberInfo (0x39a39e0) 在 RawB4Bool 后追加 1B RawC4
    private static void WriteMember110(PacketWriter writer, Client110RaidMemberView member110)
    {
        ArgumentNullException.ThrowIfNull(member110);
        var member = member110.Base;
        ArgumentNullException.ThrowIfNull(member);

        writer.U16(member.Id).U8(member.MatchRaw04);
        WriteTextBlock(writer, member.NameBytes, LocalRaidPackets.MaximumTextBytes);

        var prefix = member.Prefix;
        writer
            .U8(unchecked((byte)prefix.Raw30)).U8(prefix.Raw34).U8(prefix.Raw35).U8(prefix.Raw36).U32(prefix.Raw38)
            .U8(prefix.Raw3C).U8(prefix.Raw3D).U8(prefix.Raw40).U32(prefix.Raw44).U16(prefix.Raw48).U32(prefix.Raw4A)
            .U8(prefix.DiscardedRaw);

        WriteTextBlock(writer, member.SecondaryNameBytes, LocalRaidPackets.MaximumSecondaryNameBytes);
        writer
            .U8(member.Status.Raw78).U16(member.Status.Raw7A).U32(member.Status.Raw7C)
            .U32(checked((uint)member.Pairs.Count));
        foreach (var pair in member.Pairs)
            writer.U32(pair.Key).U32(pair.Value);

        var tail = member.Tail;
        writer
            .U8(tail.Raw98Bool).U8(tail.RawA8Bool).U32(tail.Raw9C).U8(tail.Raw99EqualsOne).U16(tail.RawA0).U8(tail.RawA2)
            .U32(tail.RawA4).U8(tail.RawB8).U8(tail.RawBC).U8(tail.RawC0).U32(tail.RawAC).U32(tail.RawB0).U8(tail.RawB4Bool)
            .U8(member110.RawC4); // +1B 110CN [member+0xc4]
    }

    private static void WriteTextBlock(PacketWriter writer, byte[] bytes, int maximum)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > maximum || bytes.Contains((byte)0))
            throw new ProtocolException("110CN raid encoded text exceeds native capacity or contains NUL");
        writer.Block(bytes);
    }

    private static uint NormalizeMapLocation(uint location)
    {
        if (location == MapLocationNormalizeSource)
            return MainBaseLocationId;
        if (location is < MapLocationMin or > MapLocationMax)
            throw new ProtocolException($"Bakal map location {location} is outside native range 1..54");
        return location;
    }

    private static Client110BakalC2SPaddingSpec FixedSpec(ushort opcode, int length, bool hasEmbedded13ByteHeader)
        => new(opcode, length, hasEmbedded13ByteHeader, body => body.Length >= length ? length : null);

    private static int? TryDynamicStringLength(ReadOnlySpan<byte> body, int offset, int maxBytes)
    {
        if (offset + 4 > body.Length)
            return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset, 4));
        if (len < 0 || len > maxBytes || offset + 4 + len > body.Length)
            return null;
        return offset + 4 + len;
    }

    private static ReadOnlySpan<byte> TrimTrailingZeroPadding(ReadOnlySpan<byte> body, int logicalLength, string name)
    {
        if (body.Length == logicalLength)
            return body;
        if (body.Length < logicalLength)
            throw new ProtocolException($"{name} requires at least {logicalLength} bytes, got {body.Length}");
        int pad = body.Length - logicalLength;
        if (pad >= MaxAesZeroPadBytes || body.Slice(logicalLength).IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"{name} contains unexpected trailing bytes beyond {logicalLength} bytes");
        return body.Slice(0, logicalLength);
    }

    private static void EnsureEndOrZeroPadding(ref PacketReader reader, string name)
    {
        int remaining = reader.Remaining;
        if (remaining == 0)
            return;
        if (remaining >= MaxAesZeroPadBytes)
            throw new ProtocolException($"{name} has {remaining} unexpected trailing bytes");
        var tail = reader.Raw(remaining);
        if (tail.IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException($"{name} contains non-zero trailing bytes after logical end");
        reader.End();
    }

    private static void RequireU8Count(int count, string label)
    {
        if (count is < 0 or > byte.MaxValue)
            throw new ProtocolException($"{label} exceeds U8 wire width");
    }
}
