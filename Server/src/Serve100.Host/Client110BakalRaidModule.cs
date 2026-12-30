using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 巴卡尔 17 张副本与大地图节点元数据描述。
/// 可由外部目录（如 Client110LegionBakalCatalog）通过 <see cref="Client110BakalRaidOptions.CustomDungeons"/> 注入覆盖。
/// </summary>
public sealed record Client110BakalDungeonSpec(
    uint DungeonId,
    string Name,
    uint MapLocationId,
    uint MonsterType,
    bool IsDragonLord = false,
    bool IsFinalBoss = false,
    bool SpawnOnRaidStart = true);

/// <summary>
/// 110CN 巴卡尔攻坚战模块配置项（支持外部目录注入与单测时钟替换）。
/// </summary>
public sealed record Client110BakalRaidOptions(
    bool StrictGates = false,
    ushort ChannelId = Client110BakalRaidPackets.ChannelId,
    ushort TownId = Client110BakalRaidPackets.TownId,
    uint RaidDurationSeconds = 3600,
    uint BiddingStartPrice = 100_000,
    uint BiddingMinIncrement = 50_000,
    IReadOnlyList<Client110BakalDungeonSpec>? CustomDungeons = null,
    IReadOnlyList<uint>? CustomRewardPool = null,
    TimeProvider? Clock = null,
    ILocalItemTemplates? ItemTemplates = null,
    Action<IEnumerable<uint>>? PrepareItems = null,
    Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? RewardGranter = null,
    bool EnableInvaderWaveTimer = true,
    Client110LegionEquipmentRewardPool? EquipmentRewards = null,
    uint AuctionBidSeconds = 10,
    uint AuctionBreakSeconds = 5,
    bool EnableAuctionTimer = true,
    uint MiniBossRespawnSeconds = 300,
    uint GatekeeperRespawnSeconds = 870,
    bool EnableAngerAndTimeoutFailure = true,
    uint AuctionInitialGraceSeconds = 15,
    bool EnforceReviveCoinLimit = true,
    bool EnableEmptyPalaceAnger = true,
    uint EmptyPalaceAngerGraceSeconds = 180,
    uint EmptyPalaceAngerPerSecond = 10,
    uint ReconnectHoldSeconds = 300,
    uint StartCountdownSeconds = 0,
    uint CampTeleportMoveCooldownMs = 1500,
    bool EnforceDragonHpLock = true,
    bool EnableDragonAwakenAnger = true,
    uint OccupiedPalaceAngerPerSecond = 1,
    bool RequireMultiPartyForEmptyPalaceAnger = false,
    uint NormalEmptyPalaceAngerGraceSeconds = 120,
    uint HardEmptyPalaceAngerGraceSeconds = 420,
    uint PalaceCombatTimeLimitSeconds = 600,
    uint NormalPalaceRetryCooldownSeconds = 300,
    uint HardPalaceRetryCooldownSeconds = 480,
    bool UseAuthenticInitialConsumables = true,
    uint MinimalDungeonClearCount = 2,
    bool EnableRevivalCooldown = false,
    bool EnableLastBlowTransition = true,
    uint EntryTicketItemId = 10337790u,
    bool EnforceEntryTicket = false,
    uint MaxPotionCount = 10,
    uint GuaranteePartyPotionCount = 5,
    ImmutableHashSet<uint>? LimitedPotionItemIds = null,
    uint GuaranteePartyCoinCount = 2,
    uint LastBlowAutoEnterDelayMs = 3000,
    bool EndRaidOnPalaceClear = false,
    bool EventDrivenEndingEnabled = false,
    uint EndingMovieSeconds = 50,
    uint EndingCardsSeconds = 20,
    Client110BakalAuctionCatalog? AuctionCatalog = null,
    Client110BakalMonsterBuffCatalog? MonsterBuffCatalog = null,
    bool EnforceWeeklyQuotas = false,
    IClient110AdvancedDungeonStore? WeeklyStore = null,
    uint Phase2PublishTimeoutMs = 3000,
    bool EnableRetreatPenaltyCooldown = true,
    ImmutableArray<uint> RetreatPenaltySeconds = default,
    Client110BakalFlipCatalog? FlipCatalog = null);

/// <summary>
/// 110CN 机械崛起：巴卡尔攻坚战（RaidType=8, 频道 83, TownId=152）端到端 17 图大地图 + 翻牌 + 竞拍状态机模块。
/// 仅在频道 83、巴卡尔城镇 152 或活跃巴卡尔攻坚团上下文中接管；对普通频道与其他团本 100% 透传零副作用。
/// </summary>
public static partial class Client110BakalRaidModule
{
    public const uint FirstDungeonId = 100003149u;
    public const uint LastDungeonId = 100003165u;
    public const uint BakalPalaceDungeonId = 100003149u;
    public const uint BakalIceDragonDungeonId = 100003150u;
    public const uint BakalFinalStrikeDungeonId = 100003165u;
    public const uint BakalPalacePhase1MonsterCode = 109014482u;
    public const uint BakalPalacePhase2MonsterCode = 109014483u;
    public const uint BakalPalaceFirstEnterMapId = 100007529u; // 首进正殿王座过场图（内置 109105654 + phase shift -> 100007434）
    public const uint BakalPhase2HpThresholdPer10000 = 4500u;

    public const byte RaidStateRecruiting = 0;
    public const byte RaidStatePreparing = 1;  // 国服开团 3 秒倒计时准备态（N574=1 + N581，倒计时结束后再切 2 进营地并展示战况）
    public const byte RaidStateRunning = 2;    // 原生 0x1411f89f0 / 0x1411ff7a0(0x2d) / N574(0x1439ac910 case 2) 硬性要求进行中为 2
    public const byte RaidStateCleared = 5;    // 原生 0x1411ff7a0 掩码 0x2d(bit 5) 与 N574(case 5) 通关结算态
    public const byte RaidStateStandbyVote = 6; // 原生 0x140993500 作战重整/待命投票态

    // 原生 DNF.exe 0x1411f8b84 -> 0x1439b30a0 实证：
    // N572 地下城状态必须 == 0 才允许副本内跨格门进入，非 0 触发 0x5f601c7（无法进入）
    public const byte DungeonStateOpen = 0;
    public const byte DungeonStateLocked = 1;
    public const byte DungeonStateCleared = 2;

    // 原生 DNF.exe 0x14121ef1f / 0x1411ea420 / 0x14122ad40 与 bakal.etc 实证的 N570 符号键：
    public const uint SymbolBakalAnger = 200u;           // 0xc8 [BAKAL ANGER]（0..10000 狂暴值）
    public const uint SymbolBakalHp = 201u;              // 0xc9 [BAKAL HP]（slot 24 巴卡尔血条）
    public const uint SymbolSparazziHp = 202u;           // 0xca [SPARAZZI HP]（slot 12 邪龙血条）
    public const uint SymbolSkasaHp = 203u;              // 0xcb [SKASA HP]（slot 26 冰龙血条）
    public const uint SymbolHismaHp = 204u;              // 0xcc [HISMA HP]（slot 40 狂龙血条）
    public const uint SymbolSparazziAwaken = 205u;       // 0xcd [SPARAZZI AWAKEN]
    public const uint SymbolSkasaAwaken = 206u;          // 0xce [SKASA AWAKEN]
    public const uint SymbolHismaAwaken = 207u;          // 0xcf [HISMA AWAKEN]
    public const uint SymbolIsExistSwan = 208u;          // 0xd0 [IS EXIST SWAN]
    public const uint SymbolIsExistSteich = 209u;        // 0xd1 [IS EXIST STEICH]
    public const uint SymbolIsExistEclair = 210u;        // 0xd2 [IS EXIST ECLAIR]
    public const uint SymbolIsExistBasilisk = 211u;      // 0xd3 [IS EXIST BASILISK]
    public const uint SymbolIsExistBlona = 212u;         // 0xd4 [IS EXIST BLONA]
    public const uint SymbolIsExistGerda = 213u;         // 0xd5 [IS EXIST GERDA]
    public const uint SymbolIsExistNympha = 214u;        // 0xd6 [IS EXIST NYMPHA]
    public const uint SymbolPartyDamageFirst = 217u;     // 217..219 巴卡尔 / 220..222 邪龙 / 223..225 冰龙 / 226..228 狂龙 3队伤害累加键
    public const uint SymbolPartyDamageLast = 228u;
    // 原生 DNF.exe 0x11fea70 / 0x11f6a80 / 0x11f5750..0x11fe0d0 实证：全部 8 处巴卡尔原版 NPC 弹窗提醒硬门控校验 0x6b (107) != 0；
    // bakal.etc 行 458 在开团初始化执行 [SET] [1PHASE INIT] 1。
    public const uint SymbolPhase1Init = 107u;           // 0x6b [1PHASE INIT]（开团置 1 解锁原版 NPC 提醒）
    // 原生 DNF.exe 0x11eae9a..0x11eaef0 / 0x11eb059 实证：0xe6 为 [BAKAL PHASE]（0=1阶段109014482 + 50%锁血；1=2阶段109014483）
    public const uint SymbolBakalPhase = 230u;           // 0xe6 [BAKAL PHASE] (0=P1, 1=P2)
    public const uint PalaceRetryTimeGroup = 1u;         // bakal.etc [RETRY TIME GROUP] 1（正殿蚕食/侵蚀再入场冷却组，随 N578 Pairs 下发）
    public const uint SymbolBakalHpUnlockGrade = 231u;   // 0xe7 [BAKAL HP UNLOCK GRADE]（初始 3，每杀一龙减 1）
    // 原生 DNF.exe 0x141ffd6b0 实证：困难模式三龙击杀后的对策武器符号（0xf0/0xf1/0xf2）
    internal const uint SymbolHardOpening = 256u; // 正殿客户端补丁专用，仅由服务端控制
    public const uint SymbolSparazziCounterWeapon = 240u; // 0xf0 [SPARAZZI COUNTER WEAPON]
    public const uint SymbolSkasaCounterWeapon = 241u;    // 0xf1 [SKASA COUNTER WEAPON]
    public const uint SymbolHismaCounterWeapon = 242u;    // 0xf2 [HISMA COUNTER WEAPON]

    // 原生 DNF.exe 0x1411fb360 (BakalRaidManager::OnTimerChanged) 实证的 N583 keyKind 键位：
    public const sbyte TimerKeySparazziAwaken = 2;       // 邪龙苏醒倒计时 (slot 12)
    public const sbyte TimerKeySkasaAwaken = 3;          // 冰龙苏醒倒计时 (slot 26)
    public const sbyte TimerKeyHismaAwaken = 4;          // 狂龙苏醒倒计时 (slot 40)
    public const sbyte TimerKeyBasiliskRespawn = 5;      // 巴斯利斯克重生倒计时 (slot 23)
    public const sbyte TimerKeyBlonaRespawn = 6;         // 布洛娜重生倒计时 (slot 7)
    public const sbyte TimerKeyGerdaRespawn = 7;         // 格尔达重生倒计时 (slot 25)
    public const sbyte TimerKeyNymphaRespawn = 8;        // 宁帕重生倒计时 (slot 47)
    public const sbyte TimerKeySwanRespawn = 9;          // 斯万重生倒计时 (slot 2 = 100007461 (1,0))
    public const sbyte TimerKeySteichRespawn = 10;       // 斯特伊奇重生倒计时 (slot 28 = 100007473 (1,0))
    public const sbyte TimerKeyEclairRespawn = 11;       // 埃克莱尔重生倒计时 (slot 35 = 100007489 (0,1))
    public const sbyte TimerKeyEmptyPalaceAnger = 27;    // 正殿空房狂暴倒计时 (slot 24, bakal.etc [SET TIMER] 27 24 120)
    public const sbyte TimerKeyPalaceCombatLimit = 28;   // 正殿小队单次作战限时 600s (slot 24, bakal.etc [SET TIMER] 28 24 600; 0x1202b30 HUD + 0x11fb579 吹飞演出)
    public const uint TimerSlotPalaceCombatLimit = 24u;
    public const sbyte TimerKeyLastBlow = 28;            // 最后一击 180s 倒计时 (slot 56, bakal.etc [SET TIMER] 28 56 180)
    public const uint TimerSlotLastBlow = 56u;

    // 原生 0x14121f564 / 0x1412191d9 / 0x1411f4211 实证：
    // 0 = 活跃可见（大地图正常显示三龙与怪物图标）；1 = 锁定/隐藏图标；2 = 战斗内血量刷新；3 = 空闲/已清除（构造默认值）
    private const uint MonsterStateActive = 0;
    private const uint MonsterStateLockedOrHidden = 1;
    private const uint MonsterStateHpRefresh = 2;
    private const uint MonsterStateIdleOrCleared = 3;

    // DNF.exe 0x11f3fc0 / 0x11f25d0 实证：eventType 12/13 均为攻城怪(12=暴龙/13=钢铁龙战车)撞击营地(mode=2)，
    // 仅允许 locationId ∈ {11, 22, 51}，严禁用于普通节点击破，否则大地图打开时越界读 m_nodes[55](this+0xd18) 必现闪退。
    private const uint VisualEventCampAttacked = 13;

    private static bool TryGetDragonHpSymbolByLocation(uint locationId, out uint symbolKey)
    {
        symbolKey = locationId switch
        {
            24u => SymbolBakalHp,
            12u => SymbolSparazziHp,
            26u => SymbolSkasaHp,
            40u => SymbolHismaHp,
            _ => 0u
        };
        return symbolKey != 0u;
    }

    private static bool TryGetDragonAwakenSymbolByDungeon(uint dungeonId, out uint symbolKey)
    {
        symbolKey = dungeonId switch
        {
            100003151u => SymbolSparazziAwaken,
            100003150u => SymbolSkasaAwaken,
            100003152u => SymbolHismaAwaken,
            _ => 0u
        };
        return symbolKey != 0u;
    }

    private static bool TryGetExistSymbolByDungeon(uint dungeonId, out uint symbolKey)
    {
        symbolKey = dungeonId switch
        {
            100003153u => SymbolIsExistSwan,
            100003155u => SymbolIsExistSteich,
            100003159u => SymbolIsExistEclair,
            100003157u => SymbolIsExistBasilisk,
            100003154u => SymbolIsExistBlona,
            100003156u => SymbolIsExistGerda,
            100003158u => SymbolIsExistNympha,
            _ => 0u
        };
        return symbolKey != 0u;
    }

    private static readonly ushort[] SharedRaidOpcodes =
    [
        LocalRaidRecruitPackets.ApplyOpcode,              // 10 (kind=10 巴卡尔申请/邀请入团; kind=0 巴卡尔频道显式拒普通散队)
        LocalRaidRecruitPackets.ReplyOpcode,              // 11 (kind=10 巴卡尔审批/接受/拒绝入团; kind=0 开团自动入队确认)
        12,                                               // 12 (巴卡尔开团 N581 单人小队自动确认)
        13,                                               // 13 (巴卡尔小队退出/退回待编队)
        14,                                               // 14 (巴卡尔小队踢人显式拦截，引导由团长走 C661)
        LocalPartyPeerPackets.TransferLeaderOpcode,       // 121 (巴卡尔小队长权限移交)
        Client110BakalRaidPackets.EntryCostOpcode,        // 650
        Client110BakalRaidPackets.EndingMovieOpcode,
        Client110BakalRaidPackets.SelectRewardCardOpcode, // 652
        Client110BakalRaidPackets.SymbolRequestOpcode,    // 654
        Client110BakalRaidPackets.CreateOpcode,           // 656
        Client110BakalRaidPackets.LeaveOpcode,            // 657
        Client110BakalRaidPackets.StartOpcode,            // 658
        Client110BakalRaidPackets.WaitingOpcode,          // 659
        Client110BakalRaidPackets.RejoinOpcode,           // 660
        Client110BakalRaidPackets.ManagerOpcode,          // 661
        Client110BakalRaidPackets.UpdateOpcode,           // 662
        Client110BakalRaidPackets.SearchOpcode,           // 825
        LocalRaidRecruitPackets.TargetInfoOpcode,         // 883 (巴卡尔目标攻坚队查询)
        Client110BakalRaidPackets.RequestRaidInfoOpcode,  // 1353
        Client110BakalRaidPackets.LeaderTargetMarkOpcode, // 1634
        Client110BakalRaidPackets.BiddingBidOpcode,       // 1901
        Client110BakalRaidPackets.DungeonDirectMoveOpcode // 2061
    ];

    private static readonly ushort[] BakalExclusiveOpcodes =
    [
        Client110BakalRaidPackets.CombatReportRequestOpcode, // 2068
        Client110BakalRaidPackets.DungeonOrCombatSyncOpcode, // 2069
        Client110BakalRaidPackets.MonsterHpReportOpcode,     // 2070
        Client110BakalRaidPackets.UseBuffOrItemOpcode,       // 2071
        Client110BakalRaidPackets.BakalFinishLoadingOpcode,  // 2072
        Client110BakalRaidPackets.RetreatOrBaseMoveOpcode,   // 2073
        Client110BakalRaidPackets.VoteRequestOrCastOpcode,   // 2088
        Client110BakalRaidPackets.RefreshQueryOpcode         // 2120
    ];

    private static readonly ushort[] WrappedGameplayOpcodes =
    [
        2,   // P2P 端点注册后刷新巴卡尔小队 N11/N9/N26
        3,   // 退出游戏离场清理（防止僵尸团员）
        7,   // 返回角色选择离场清理（防止换角污染团员状态）
        16,  // 进图
        18,  // 背包移动/取存（招募期门票变动自动刷新全团 N585）
        21,  // NPC 商店购买（买门票礼盒后自动刷新全团 N585）
        22,  // NPC 商店出售（门票变动自动刷新全团 N585）
        26,  // 物品销毁/仓库移动（门票变动自动刷新全团 N585）
        35,  // 城镇落地位置同步（解锁出图后挂起邮件投递）
        36,  // 城镇区域切换（未开团禁止进入作战营地 Area 2/3/4）
        37,  // 副本加载完成
        39,  // 怪物击杀（多人小队归属归一化 + 幂等回空 N38 + 镜像队友）
        40,  // 玩家死亡
        41,  // 复活币复活（全团上限校验 + 多人观战防误踢）
        42,  // 副本返回城镇
        44,  // 副本内使用药水/消耗品（受限恢复药水上限校验与 N2299 剩余次数同步；招募期门票变动刷新 N585）
        45,  // 副本房间切换（实时按 MapId->Slot 更新 N2293 大地图小队位置并解锁跨格传送门）
        46,  // 副本通关结算
        72,  // 结算退出
        95,  // 领取邮件附件（领门票后自动刷新全团 N585）
        117, // 领主击杀确认（多人小队归属归一化）
        120, // 进城同步
        143, // 进城初始化
        160, // 开启随机/礼盒（开出不灭之火花意志后自动刷新全团 N585）
        510  // 开启选择礼盒（开出门票后自动刷新全团 N585）
    ];

    /// <summary>
    /// 巴卡尔 17 张副本（100003149~100003165）内置权威表，严格对齐原生 PVF
    /// <c>contents/2022/bakalraid/etc/bakalmonster.cos</c>、<c>bakal.etc</c> 与客户端 <c>0x146133f60</c> 分类枚举
    ///（MonsterType 1..16，大地图格子 1..51，52/53/54 保留给三大营地；100003165 为终结演出不占用怪物槽位）。
    /// </summary>
    public static readonly IReadOnlyList<Client110BakalDungeonSpec> DefaultDungeons =
    [
        new(100003149u, "爆龙王正殿",     24, 1,  IsDragonLord: true,  IsFinalBoss: true),  // bakal (class 7)
        new(100003150u, "冰龙的彻寒堂",   26, 3,  IsDragonLord: true,  IsFinalBoss: false), // skasa (class 6)
        new(100003151u, "邪龙的魂魄堂",   12, 2,  IsDragonLord: true,  IsFinalBoss: false), // sparazzi (class 6)
        new(100003152u, "狂龙的灭尽堂",   40, 4,  IsDragonLord: true,  IsFinalBoss: false), // hisma (class 6)
        new(100003153u, "褪色的贮金库",   2,  9,  IsDragonLord: false, IsFinalBoss: false), // swan (class 2, [boss map] (1,0)=100007461=slot 2)
        new(100003154u, "虚空魂仓",       7,  6,  IsDragonLord: false, IsFinalBoss: false), // blona (class 5)
        new(100003155u, "雾中楼阁",       28, 10, IsDragonLord: false, IsFinalBoss: false), // steich (class 2, [boss map] (1,0)=100007473=slot 28)
        new(100003156u, "永滞之湖",       25, 7,  IsDragonLord: false, IsFinalBoss: false), // gerda (class 5)
        new(100003157u, "爆龙王正殿入口", 23, 5,  IsDragonLord: false, IsFinalBoss: false), // basilisk (class 5)
        new(100003158u, "废墟之花园",     47, 8,  IsDragonLord: false, IsFinalBoss: false), // nympha (class 5)
        new(100003159u, "恶斗之狱",       35, 11, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: true),  // eclair (class 2, [boss map] (0,1)=100007489=slot 35)
        new(100003160u, "爆龙王御道",     22, 12, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: false), // 通路(22/21/20/19)，开团不刷怪
        new(100003161u, "龙牙廊入口",     8,  13, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: false), // 通路(8..11)，开团不刷怪
        new(100003162u, "龙牙廊（南）",   48, 14, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: false), // 通路(48..51)，开团不刷怪
        new(100003163u, "龙牙廊（北）",   13, 15, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: false), // 通路(13..18)，开团不刷怪
        new(100003164u, "龙爪廊",         41, 16, IsDragonLord: false, IsFinalBoss: false, SpawnOnRaidStart: false), // 通路(41..46)，开团不刷怪
        new(100003165u, "最后一击",       0,  0,  IsDragonLord: true,  IsFinalBoss: true,  SpawnOnRaidStart: false)  // 终结演出，不占大地图怪物槽
    ];

    /// <summary>
    /// 巴卡尔全量 51 格 <c>MapId -&gt; Slot (1..51)</c> 权威映射，直接提取自原生 PVF
    /// <c>contents/2022/bakalraid/etc/clientbakalslotscript.cos</c>，用于进图与 C45 切房实时更新 N2293 小队坐标。
    /// </summary>
    public static readonly ImmutableDictionary<uint, uint> MapIdToLocationSlot =
        ImmutableDictionary.CreateRange(new KeyValuePair<uint, uint>[]
        {
            // slot 1..6: 100003153 褪色的贮金库
            new(100007460u, 1u), new(100007461u, 2u), new(100007462u, 3u),
            new(100007463u, 4u), new(100007464u, 5u), new(100007465u, 6u),
            // slot 7: 100003154 虚空魂仓 (blona)
            new(100007525u, 7u), new(100007469u, 7u), new(100007470u, 7u), new(100007471u, 7u),
            // slot 8..11: 100003161 龙牙廊入口
            new(100007501u, 8u), new(100007502u, 9u), new(100007503u, 10u), new(100007504u, 11u),
            // slot 12: 100003151 邪龙的魂魄堂 (sparazzi)
            new(100007446u, 12u), new(100007447u, 12u), new(100007448u, 12u), new(100007449u, 12u),
            new(100007450u, 12u), new(100007451u, 12u), new(100007452u, 12u), new(100007453u, 12u),
            new(100007454u, 12u), new(100007455u, 12u),
            // slot 13..18: 100003163 龙牙廊（北）
            new(100007509u, 13u), new(100007510u, 14u), new(100007511u, 15u),
            new(100007512u, 16u), new(100007513u, 17u), new(100007514u, 18u),
            // slot 22..19: 100003160 爆龙王御道 (0,0)->22, (1,0)->21, (2,0)->20, (3,0)->19
            new(100007497u, 22u), new(100007498u, 21u), new(100007499u, 20u), new(100007500u, 19u),
            // slot 23: 100003157 爆龙王正殿入口 (basilisk)
            new(100007484u, 23u), new(100007485u, 23u), new(100007527u, 23u),
            // slot 24: 100003149 爆龙王正殿 (bakal)
            new(100007430u, 24u), new(100007431u, 24u), new(100007432u, 24u), new(100007433u, 24u),
            new(100007434u, 24u), new(100007435u, 24u), new(100007436u, 24u), new(100007437u, 24u),
            new(100007438u, 24u), new(100007931u, 24u), new(100007759u, 24u), new(100007760u, 24u),
            new(100007761u, 24u), new(100007762u, 24u), new(100007763u, 24u), new(100007764u, 24u),
            new(100007765u, 24u), new(100007766u, 24u), new(100007767u, 24u), new(100007529u, 24u),
            // slot 25: 100003156 永滞之湖 (gerda)
            new(100007482u, 25u), new(100007483u, 25u), new(100007526u, 25u),
            // slot 26: 100003150 冰龙的彻寒堂 (skasa)
            new(100007439u, 26u), new(100007440u, 26u), new(100007441u, 26u), new(100007442u, 26u),
            new(100007443u, 26u), new(100007444u, 26u), new(100007445u, 26u),
            // slot 27..33: 100003155 雾中楼阁
            new(100007472u, 27u), new(100007473u, 28u), new(100007474u, 29u), new(100007475u, 30u),
            new(100007476u, 31u), new(100007477u, 32u), new(100007478u, 33u),
            // slot 34..39: 100003159 恶斗之狱
            new(100007488u, 34u), new(100007489u, 35u), new(100007490u, 36u),
            new(100007491u, 37u), new(100007492u, 38u), new(100007493u, 39u),
            // slot 40: 100003152 狂龙的灭尽堂 (hisma)
            new(100007456u, 40u), new(100007457u, 40u), new(100007458u, 40u), new(100007459u, 40u),
            // slot 41..46: 100003164 龙爪廊
            new(100007517u, 41u), new(100007518u, 42u), new(100007519u, 43u),
            new(100007520u, 44u), new(100007521u, 45u), new(100007522u, 46u),
            // slot 47: 100003158 废墟之花园 (nympha)
            new(100007486u, 47u), new(100007487u, 47u), new(100007528u, 47u),
            // slot 48..51: 100003162 龙牙廊（南）
            new(100007505u, 48u), new(100007506u, 49u), new(100007507u, 50u), new(100007508u, 51u)
        });

    /// <summary>
    /// 巴卡尔攻坚战真实可落库奖励池（爆龙王印章/燃烧的爆龙王印章/勇者光迹/金绿柱石/雾核/史诗灵魂/巴卡尔卡片宝珠/龙之业火）。
    /// </summary>
    public static readonly IReadOnlyList<uint> DefaultRewardPool =
    [
        10336284u, 10336285u, 10336319u, 10327283u,
        10345004u, 10158124u, 10337982u, 10337983u,
        10337702u, 10337703u, 10337789u
    ];

    public static bool IsBakalDungeon(uint dungeonId)
        => dungeonId is >= FirstDungeonId and <= LastDungeonId;

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        bool strictGates = false)
        => Routes(inner, new Client110BakalRaidOptions(StrictGates: strictGates));

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Client110BakalRaidOptions options)
        => Routes(inner, options, new Client110BakalRaidCoordinator(options));

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Client110BakalRaidOptions options,
        Client110BakalRaidCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(coordinator);
        return BuildRoutes(inner, coordinator);
    }

    internal static IFrameHandler WrapGameplayBridge(Client110BakalRaidCoordinator coordinator, IFrameHandler inner)
        => new GameplayBridgeHandler(coordinator, inner);

    internal static void RegisterRoutes(
        RouteTableBuilder builder,
        Client110BakalRaidCoordinator coordinator,
        bool includeEntrySyncWrapped = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(coordinator);

        foreach (ushort opcode in SharedRaidOpcodes)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode);
            builder.WrapOrAdd(key, inner => new SharedRaidDispatchHandler(coordinator, inner), "Client110BakalRaid");
        }

        foreach (ushort opcode in BakalExclusiveOpcodes)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode);
            builder.AddUnique(key, new BakalExclusiveHandler(coordinator), "Client110BakalRaid");
        }

        foreach (ushort opcode in WrappedGameplayOpcodes)
        {
            if (!includeEntrySyncWrapped && opcode is 120 or 143)
                continue;
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode);
            builder.WrapIfPresent(key, inner => new GameplayBridgeHandler(coordinator, inner));
        }
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> BuildRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Client110BakalRaidCoordinator coordinator)
    {
        var sharedSet = new HashSet<ushort>(SharedRaidOpcodes);
        var exclusiveSet = new HashSet<ushort>(BakalExclusiveOpcodes);
        var wrappedSet = new HashSet<ushort>(WrappedGameplayOpcodes);
        var seenShared = new HashSet<ushort>();
        var seenExclusive = new HashSet<ushort>();

        foreach (var route in inner)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: LocalEntryPackets.RequestClass })
            {
                if (sharedSet.Contains(route.Key.Opcode))
                {
                    seenShared.Add(route.Key.Opcode);
                    yield return new(route.Key, new SharedRaidDispatchHandler(coordinator, route.Value));
                    continue;
                }
                if (exclusiveSet.Contains(route.Key.Opcode))
                {
                    seenExclusive.Add(route.Key.Opcode);
                    yield return new(route.Key, new BakalExclusiveHandler(coordinator));
                    continue;
                }
                if (wrappedSet.Contains(route.Key.Opcode))
                {
                    yield return new(route.Key, new GameplayBridgeHandler(coordinator, route.Value));
                    continue;
                }
            }
            yield return route;
        }

        foreach (ushort opcode in SharedRaidOpcodes)
        {
            if (!seenShared.Contains(opcode))
                yield return GameRoute(opcode, new SharedRaidDispatchHandler(coordinator, inner: null));
        }

        foreach (ushort opcode in BakalExclusiveOpcodes)
        {
            if (!seenExclusive.Contains(opcode))
                yield return GameRoute(opcode, new BakalExclusiveHandler(coordinator));
        }
    }

    private static KeyValuePair<RouteKey, IFrameHandler> GameRoute(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, LocalEntryPackets.RequestClass, opcode), handler);

    // -------------------------------------------------------------------------
    // 路由处理器
    // -------------------------------------------------------------------------

    private sealed class SharedRaidDispatchHandler(
        Client110BakalRaidCoordinator coordinator,
        IFrameHandler? inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (packet.Opcode == Client110BakalRaidPackets.RequestRaidInfoOpcode)
            {
                if (coordinator.IsBakalContext(context, requestedRaidType: null) || inner is null)
                    return await coordinator.HandleRequestRaidInfoAsync(packet, context, token);
                return await inner.HandleAsync(packet, context, token);
            }

            if (packet.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode)
            {
                if (coordinator.IsBakalContext(context, requestedRaidType: null) || inner is null)
                    return await coordinator.HandleDirectMoveAsync(packet, context, token);
                return await inner.HandleAsync(packet, context, token);
            }

            if (packet.Opcode is LocalRaidRecruitPackets.ApplyOpcode or LocalRaidRecruitPackets.ReplyOpcode)
            {
                bool isKind10 = packet.Body.Length >= 3 && packet.Body[2] == LocalRaidRecruitPackets.RecruitKindRaw;
                bool isKind0Apply = packet.Opcode == LocalRaidRecruitPackets.ApplyOpcode
                    && packet.Body.Length >= 3 && packet.Body[2] == 0;
                bool isKind0Reply = packet.Opcode == LocalRaidRecruitPackets.ReplyOpcode
                    && packet.Body.Length >= 3 && packet.Body[2] == 0;
                if (isKind10 && coordinator.IsBakalContext(context, requestedRaidType: null))
                {
                    return packet.Opcode == LocalRaidRecruitPackets.ApplyOpcode
                        ? await coordinator.HandleRecruitApplyAsync(packet, context, token)
                        : await coordinator.HandleRecruitReplyAsync(packet, context, token);
                }
                if (isKind0Apply && coordinator.IsBakalContext(context, requestedRaidType: null))
                    return await coordinator.HandleOrdinaryPartyApplyRejectedAsync(packet, context, token);
                if (isKind0Reply && coordinator.IsBakalContext(context, requestedRaidType: null))
                    return await coordinator.HandleAutoPartyConfirmAsync(packet, context, token);
                if (inner is not null)
                    return await inner.HandleAsync(packet, context, token);
                return new("BakalRaidPassthroughSkipped", $"opcode={packet.Opcode}");
            }

            if (packet.Opcode is 12 or 13 or 14 or LocalPartyPeerPackets.TransferLeaderOpcode)
            {
                if (coordinator.IsBakalContext(context, requestedRaidType: null))
                {
                    return packet.Opcode switch
                    {
                        12 => await coordinator.HandleAutoPartyCreateAsync(packet, context, token),
                        13 => await coordinator.HandlePartyLeaveAsync(packet, context, token),
                        14 => await coordinator.HandlePartyKickAsync(packet, context, token),
                        LocalPartyPeerPackets.TransferLeaderOpcode => await coordinator.HandlePartyTransferLeaderAsync(packet, context, token),
                        _ => new("BakalRaidPassthroughSkipped", $"opcode={packet.Opcode}")
                    };
                }
                if (inner is not null)
                    return await inner.HandleAsync(packet, context, token);
                return new("BakalRaidPassthroughSkipped", $"opcode={packet.Opcode}");
            }

            if (packet.Opcode == LocalRaidRecruitPackets.TargetInfoOpcode)
            {
                if (coordinator.IsBakalContext(context, requestedRaidType: null))
                    return await coordinator.HandleTargetInfoAsync(packet, context, token);
                if (inner is not null)
                    return await inner.HandleAsync(packet, context, token);
                return new("BakalRaidPassthroughSkipped", $"opcode={packet.Opcode}");
            }

            byte? requestedRaidType = TryPeekRequestedRaidType(packet);
            bool includePreBakalLobby = packet.Opcode != Client110BakalRaidPackets.EntryCostOpcode;
            if (!coordinator.IsBakalContext(context, requestedRaidType, includePreBakalLobby: includePreBakalLobby))
            {
                if (inner is not null)
                    return await inner.HandleAsync(packet, context, token);
                return new("BakalRaidPassthroughSkipped", $"opcode={packet.Opcode}");
            }

            return packet.Opcode switch
            {
                Client110BakalRaidPackets.CreateOpcode => await coordinator.HandleCreateAsync(packet, context, token),
                Client110BakalRaidPackets.UpdateOpcode => await coordinator.HandleUpdateAsync(packet, context, token),
                Client110BakalRaidPackets.LeaveOpcode => await coordinator.HandleLeaveAsync(packet, context, token),
                Client110BakalRaidPackets.StartOpcode => await coordinator.HandleStartAsync(packet, context, token),
                Client110BakalRaidPackets.EntryCostOpcode => await coordinator.HandleEntryCostAsync(packet, context, token),
                Client110BakalRaidPackets.ManagerOpcode => await coordinator.HandleManagerAsync(packet, context, token),
                Client110BakalRaidPackets.SearchOpcode => await coordinator.HandleSearchAsync(packet, context, token),
                Client110BakalRaidPackets.WaitingOpcode => await coordinator.HandleWaitingAsync(packet, context, token),
                Client110BakalRaidPackets.RejoinOpcode => await coordinator.HandleRejoinAsync(packet, context, token),
                Client110BakalRaidPackets.SymbolRequestOpcode => await coordinator.HandleSymbolAsync(packet, context, token),
                Client110BakalRaidPackets.LeaderTargetMarkOpcode => await coordinator.HandleLeaderTargetMarkAsync(packet, context, token),
                Client110BakalRaidPackets.EndingMovieOpcode => await coordinator.HandleEndingMovieAsync(packet, context, token),
                Client110BakalRaidPackets.SelectRewardCardOpcode => await coordinator.HandleSelectRewardCardAsync(packet, context, token),
                Client110BakalRaidPackets.BiddingBidOpcode => await coordinator.HandleBidAsync(packet, context, token),
                _ => inner is not null
                    ? await inner.HandleAsync(packet, context, token)
                    : new("BakalRaidUnhandledOpcode", $"opcode={packet.Opcode}")
            };
        }

        private static byte? TryPeekRequestedRaidType(WirePacket packet)
        {
            if (packet.Opcode is Client110BakalRaidPackets.CreateOpcode or Client110BakalRaidPackets.UpdateOpcode
                && packet.Body.Length >= 1)
            {
                return packet.Body[0];
            }
            if (packet.Opcode == Client110BakalRaidPackets.WaitingOpcode && packet.Body.Length >= 2)
                return packet.Body[1];
            return null;
        }
    }

    private sealed class BakalExclusiveHandler(Client110BakalRaidCoordinator coordinator) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => packet.Opcode switch
            {
                Client110BakalRaidPackets.CombatReportRequestOpcode => coordinator.HandleCombatReportAsync(packet, context, token),
                Client110BakalRaidPackets.DungeonOrCombatSyncOpcode => coordinator.HandleDungeonSyncAsync(packet, context, token),
                Client110BakalRaidPackets.MonsterHpReportOpcode => coordinator.HandleMonsterHpReportAsync(packet, context, token),
                Client110BakalRaidPackets.UseBuffOrItemOpcode => coordinator.HandleUseBuffAsync(packet, context, token),
                Client110BakalRaidPackets.BakalFinishLoadingOpcode => coordinator.HandleFinishLoadingAsync(packet, context, token),
                Client110BakalRaidPackets.RetreatOrBaseMoveOpcode => coordinator.HandleRetreatOrBaseMoveAsync(packet, context, token),
                Client110BakalRaidPackets.VoteRequestOrCastOpcode => coordinator.HandleVoteAsync(packet, context, token),
                Client110BakalRaidPackets.RefreshQueryOpcode => coordinator.HandleRefreshQueryAsync(packet, context, token),
                _ => ValueTask.FromResult(new RouteResult("BakalExclusiveUnhandled", $"opcode={packet.Opcode}"))
            };
    }

    private sealed class GameplayBridgeHandler(
        Client110BakalRaidCoordinator coordinator,
        IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (packet.Opcode == 36 && context.ChannelId == coordinator.Options.ChannelId)
            {
                if (await coordinator.TryRejectPrematureCampAreaChangeAsync(packet, context, token) is { } rejectedArea)
                    return rejectedArea;
            }

            if (packet.Opcode == 41 && coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                if (await coordinator.TryRejectReviveIfExhaustedAsync(packet, context, token) is { } rejected)
                    return rejected;
            }

            if (packet.Opcode is 42 or 72 && coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                if (await coordinator.TryRejectNonLeaderDungeonRetreatAsync(packet, context, token) is { } rejectedRetreat)
                    return rejectedRetreat;
            }

            if (packet.Opcode == 44 && coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                if (await coordinator.TryRejectPotionIfExhaustedAsync(packet, context, token) is { } rejectedPotion)
                    return rejectedPotion;
            }

            WirePacket dispatchPacket = packet;
            if (packet.Opcode is 39 or 41 or 45 or 46 or 117 && coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                var (patchedPacket, shortCircuit) = await coordinator.PrepareBakalCombatPacketAsync(packet, context, token);
                if (shortCircuit is { } earlyResult)
                    return earlyResult;
                dispatchPacket = patchedPacket;
            }

            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            bool hadTownRecoveryBefore = packet.Opcode == 35
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } beforeAcc
                && context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(beforeAcc) == true;
            RouteResult? bakalMoveResult = null;
            bool? partyLocationChanged = null;
            if (dispatchPacket.Opcode == 45 && coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                (bakalMoveResult, partyLocationChanged) = await coordinator.TryHandleBakalMoveRoomAsync(dispatchPacket, context, token);
            }
            var result = bakalMoveResult ?? await inner.HandleAsync(dispatchPacket, context, token);

            if (packet.Opcode is 3 or 7)
            {
                await coordinator.HandleCharacterExitOrSwitchAsync(context, token);
                return result;
            }

            // 非频道 83 且不在活跃巴卡尔攻坚团中：
            // - 频道 82（同属 RaidType=8 等待区）进城时仍须下发 N1220 + N577 避免攻坚列表卡“正在读取队伍栏信息...”；
            // - 存在挂起巴卡尔奖励且进入/回到城镇时投递系统邮件；其余 100% 透传零额外帧。
            if (!coordinator.IsBakalContext(context, requestedRaidType: null))
            {
                if (packet.Opcode is 120 or 143 && coordinator.IsRaid8LobbyChannel(context.ChannelId))
                    await coordinator.HandleTownEntrySyncAsync(packet.Sequence, context, token);
                if (packet.Opcode is 120 or 143 or 35 or 36 or 42 or 72 && coordinator.HasPendingRewards(context))
                    await coordinator.FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                return result;
            }

            await coordinator.ObserveGameplayTransitionAsync(
                packet, context, beforeRun, result, token, hadTownRecoveryBefore, partyLocationChanged);
            return result;
        }
    }

}
