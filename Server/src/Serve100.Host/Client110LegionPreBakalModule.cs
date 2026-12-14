using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>军团/开战结算奖励发放项（供可选外部奖励委托或城镇系统邮件安全落库使用）。</summary>
public sealed record Client110LegionRewardGrant(
    string DeliveryKey,
    string ContentCode,
    string MailSender,
    string MailTitle,
    string MailBody,
    ImmutableArray<(uint ItemId, uint Count)> Items,
    uint Gold = 0);

/// <summary>
/// 110CN 军团本（失落之地：伊斯大陆 81 + 大魔法师的次元回廊 84）与机械崛起：开战（82）端到端服务端状态机与路由模块。
/// - 显式注册专属 C2S 路由：C2042, C2043, C2044, C2045, C2046, C2058, C2079, C2064, C1645；
/// - 温和包装既有进大厅/选图/进图/移动/战斗/结算路由（C4/C35/C36/C15/C16/C37/C39/C45/C72/C117），
///   仅当玩家处于频道 81/84/82 或正处于对应军团/开战副本内时介入，对普通频道与普通副本 100% 透传零副作用；
/// - 默认宽松/单刷模式（strictGates=false）：允许 1 人直接开启伊斯四小龙、次元回廊 1~4 档（含超越难度）及机械崛起：开战；
///   strictGates=true 时按 <see cref="Client110LegionBakalCatalog"/> 校验名望与周次数并返回标准客户端错误码。
/// </summary>
public static class Client110LegionPreBakalModule
{
    // DNF.exe 实证（0x1418493a0 / 0x1418493d0 / 0x1411c1710 / 0x1411c3590 / 0x1411dff37 / 0x140e5097a / 0x140acfb3c）：
    // - 0 = IDLE（待机未开始：NPC 显示“开始作战/攻坚开始”按钮 0x18c，点击确认发送 C2042）；
    // - 6 = WAIT_OPER_SELECT（待选牌态：N2263/N2322/N2468 将客户端 uiState 置为 0，配合主动推送的 ACK 2046/2079/2142(action=1, isLocked=0) 自动弹窗翻牌；未选牌前客户端禁用进入地下城）；
    // - 2 = IN_PROGRESS（已选牌就绪/战斗中：选牌确认 action=2 后切入，允许进入地下城发 C2044）；
    // - 5 = FINISHED（全通副本内封场过渡态：不与 6 冲突，不中断副本内 0x21d 翻牌 UI，退出副本回准备房间后立即重置为 0）。
    private const uint LegionContentStateIdle = 0;
    private const uint LegionContentStateInProgress = 2;
    private const uint LegionContentStateFinished = 5;
    private const uint LegionContentStateWaitOperSelect = 6;
    private const uint PreBakalStateIdle = 0;
    private const uint PreBakalStateStarting = 1;     // DNF.exe 0xe1c2ee: 播放 [start title ani] m_start_text.ani 6秒开战倒计时并锁定移动
    private const uint PreBakalStateInProgress = 2;
    private const uint PreBakalStateCleared = 3;      // DNF.exe 0xe1bfc7: 搭配 subState=1 播胜利标题与影片，演完/跳过发 C1645
    private const uint PreBakalStateReward = 5;       // DNF.exe 0xe16c2f: 回城后自动打开 0x229 开战奖励结算面板
    private const uint PreBakalSubStateVictory = 1;   // DNF.exe 0xe1c060: 1=胜利，2=失败
    private const uint PreBakalSubStateFailure = 2;   // DNF.exe 0xe1be9a / 0xe16c83: 超时失败演出与清理
    private const uint PreBakalMaxLocalGauge = 3u;    // MachineRevolution.cos [Electric Power] [max gauge] 3
    private const int PreBakalAutoReviveMaxCount = 3; // 100003219.dgn [player revive when phase change tag max count] 3
    private const byte PreBakalWaitingTown = 161;     // MachineRevolution.cos [party waiting area] 161 2 800 220
    private const byte PreBakalWaitingArea = 2;
    private const ushort PreBakalWaitingX = 800;
    private const ushort PreBakalWaitingY = 220;

    // MachineRevolution.cos [retry dungeon time] 30 60 90 120 180
    private static readonly uint[] PreBakalRetryCooldownSeconds = [30u, 60u, 90u, 120u, 180u];

    // MachineRevolution.cos [local layout] 三个 3x3 龙域外围 8 格（严格排除龙中心格 (2,1)/(5,3)/(2,5)、大本营 (0,3) 与走廊 (1,3)/(2,3)/(3,3)，防止 DNF.exe 0xe296ea 越界崩溃）
    private static readonly (byte X, byte Y)[][] PreBakalZoneOuterCells =
    [
        [(1, 2), (2, 2), (3, 2), (3, 1), (3, 0), (2, 0), (1, 0), (1, 1)], // zone 0 (z 邪龙域, regionId=1)
        [(4, 3), (4, 2), (5, 2), (6, 2), (6, 3), (6, 4), (5, 4), (4, 4)], // zone 1 (k 冰龙域, regionId=2)
        [(1, 4), (2, 4), (3, 4), (3, 5), (3, 6), (2, 6), (1, 6), (1, 5)]  // zone 2 (h 狂龙域, regionId=3)
    ];

    // MachineRevolution.cos 怪物编号（严格按 0=邪龙域z, 1=冰龙域k, 2=狂龙域h 对齐）
    private static readonly uint[] PreBakalDragonMonsterCodes = [109014950u, 109015353u, 109015103u];
    private static readonly uint[] PreBakalNamedMonsterCodes = [109015115u, 109015114u, 109015116u];
    private static readonly uint[] PreBakalBruteMonsterCodes = [109015119u, 109015117u, 109015118u];
    private static readonly uint[] PreBakalHiddenMonsterCodes = [109015128u, 109015126u, 109015127u];

    private const uint LegionGateErrorCode = 0x155u;         // 341: 客户端弹窗门槛提示 (spec-m0-legion-prebakal.json)
    private const uint PreBakalMemberCheckError = 0xd9u;     // 217: ACK2064 触发遍历 member_error_codes[4]
    private const uint PreBakalWeeklyCountError = 0xdcu;     // 220: 周入场次数不足

    private const uint IspinsSelectLimitSeconds = 30u;       // stolenlandispins.etc [operation select limit time]
    private const uint CloisterSelectLimitSeconds = 30u;     // myresdimensioncloister.etc [operation select limit time]
    private const uint DuskySelectLimitSeconds = 60u;        // duskyisland.etc [operation select limit time]

    // 真实 stolenlandispins.etc 3 阶段作战卡片池（pool 0: 1阶段 idx 1..3; pool 1: 2阶段 idx 4..7; pool 2: 3阶段 idx 8..11）
    private static readonly (short OperIndex, short OperParam)[][] IspinsOperationPools =
    [
        [(1, 87), (2, 100), (3, 75)],                   // 1阶段：狂烈攻击+87% / 强力反击+100% / 隐秘突袭+75%
        [(4, 6), (5, 15), (6, 50), (7, 5)],             // 2阶段：速战速决6分 / 攻击+15% / 韧性+50% / 药水5次
        [(8, 30), (9, 2), (10, 150), (11, 4)]           // 3阶段：攻击+30% / 药水2次 / 韧性+150% / 速战速决II 4分
    ];

    // 真实 myresdimensioncloister.etc 4 阶段作战卡片池（pool 0: 仅 idx 1，idx 2 [probability]=0 已禁用且卡隆 BossId==1 渲染 0x5f73db8 触发 vswprintf 闪退；pool 1: idx 3..4；pool 2: idx 5..8；pool 3: 超越 idx 9）
    private static readonly (short OperIndex, short OperParam)[][] CloisterOperationPools =
    [
        [(1, 37)],                                      // 1阶段：明晰知觉+37%（卡隆专属：不灭之忆）
        [(3, 35), (4, 35)],                             // 2阶段：记忆激活+35% / 记忆扭曲+35%
        [(5, 20), (6, 4), (7, 150), (8, 5)],            // 3阶段：暗黑扩张+20% / 健忘症4次 / 无精打采+150% / 速战速决5分
        [(9, 400)]                                      // 超越难度：超越之战
    ];

    // 真实 duskyisland.etc 4 阶段作战卡片池（pool 0: idx 1..4; pool 1: idx 5/6/11/12; pool 2: idx 7..10/13; pool 3: 因果毁灭 idx 15/16/17）
    private static readonly (short OperIndex, short OperParam)[][] DuskyOperationPools =
    [
        [(1, 0), (2, 3), (3, 20), (4, 1)],              // 1阶段：英雄的戒指 / 监视者的金表 / 猎月者的太刀 / 五行迷雾盔甲
        [(5, 25), (6, 25), (12, 25), (11, 2)],          // 2阶段：妖兽之牙戒指 / 心炼剑 / 无名监视者的太刀 / 无名贤者的项链
        [(7, 5), (8, 20), (9, 30), (10, 20), (13, 20)], // 3阶段：命运探索者的手表 / 神兽和谐戒指 / 清晨守望者鞋 / 星星吊坠 / 战术指挥官上衣
        [(15, 0), (16, 0), (17, 0)]                     // 因果毁灭：阶段 0/1/2 对应 15/16/17
    ];

    private static readonly ushort[] OwnedOpcodes =
    [
        Client110LegionPreBakalPackets.LegionStartOpcode,                      // 2042
        Client110LegionPreBakalPackets.LegionFailOpcode,                       // 2043
        Client110LegionPreBakalPackets.LegionEnterDungeonOpcode,               // 2044
        Client110LegionPreBakalPackets.LegionRewardEndOpcode,                  // 2045
        Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,            // 2046
        Client110LegionPreBakalPackets.PlayerRevivePhaseChangeOpcode,          // 2058
        Client110LegionPreBakalPackets.PreBakalStartOpcode,                    // 2064
        Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode, // 2079
        Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,       // 2142
        Client110LegionPreBakalPackets.PartyMovieSkipOpcode                    // 1645
    ];

    private static readonly ushort[] WrappedOpcodes = [4, 15, 16, 35, 36, 37, 39, 40, 41, 42, 45, 46, 69, 70, 72, 117, 120, 143];

    /// <summary>创建并挂载 110CN 军团与机械崛起：开战路由（简洁 3 参入口）。</summary>
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Client110LegionBakalCatalog catalog,
        bool strictGates = false)
        => Routes(inner, catalog, strictGates, rewardGranter: null, itemTemplates: null, clock: null, prepareItems: null, extraOpenEventIds: null, parties: null);

    /// <summary>创建并挂载 110CN 军团与机械崛起：开战路由（支持自定义奖励发放委托、物品模板、时钟、模板预热回调、合并 N108 活动开关、多人组队协调与开战倒计时）。</summary>
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Client110LegionBakalCatalog catalog,
        bool strictGates,
        Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? rewardGranter,
        ILocalItemTemplates? itemTemplates = null,
        Func<DateTimeOffset>? clock = null,
        Action<IEnumerable<uint>>? prepareItems = null,
        IReadOnlyList<ushort>? extraOpenEventIds = null,
        LocalPartyWorld? parties = null,
        int preBakalStartCountdownMs = 0,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        Func<RouteContext, ushort, uint, CancellationToken, ValueTask>? onContentCleared = null,
        IClient110DumplingHouseStore? dumplings = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(catalog);

        var runtime = new RuntimeState(
            catalog,
            strictGates,
            rewardGranter,
            itemTemplates,
            clock ?? (() => DateTimeOffset.UtcNow),
            prepareItems,
            MergeOpenEventIds(extraOpenEventIds),
            parties,
            Math.Max(0, preBakalStartCountdownMs),
            battlePass,
            onContentCleared, dumplings);

        return BuildRoutes(inner, runtime);
    }

    private static ImmutableArray<ushort> MergeOpenEventIds(IReadOnlyList<ushort>? extraOpenEventIds)
    {
        var seen = new HashSet<ushort>();
        var list = ImmutableArray.CreateBuilder<ushort>();
        if (extraOpenEventIds is not null)
        {
            for (int i = 0; i < extraOpenEventIds.Count; i++)
            {
                ushort id = extraOpenEventIds[i];
                if (id != 0 && seen.Add(id))
                    list.Add(id);
            }
        }
        foreach (ushort id in Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds)
        {
            if (id != 0 && seen.Add(id))
                list.Add(id);
        }
        return list.ToImmutable();
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> BuildRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        RuntimeState runtime)
    {
        var owned = new HashSet<ushort>(OwnedOpcodes);
        var wrapped = new HashSet<ushort>(WrappedOpcodes);

        foreach (var route in inner)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            {
                if (owned.Contains(route.Key.Opcode))
                    continue;

                if (wrapped.Contains(route.Key.Opcode))
                {
                    yield return new(route.Key, new PassThroughSyncWrapper(route.Value, runtime));
                    continue;
                }
            }
            yield return route;
        }

        IFrameHandler legionHandler = LocalSessionProjectionGate.Serialize(new LegionCommandHandler(runtime));
        yield return GameRoute(Client110LegionPreBakalPackets.LegionStartOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.LegionFailOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.LegionEnterDungeonOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.LegionRewardEndOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.IspinsOperationSelectOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode, legionHandler);
        yield return GameRoute(Client110LegionPreBakalPackets.PlayerRevivePhaseChangeOpcode, legionHandler);

        yield return GameRoute(
            Client110LegionPreBakalPackets.PreBakalStartOpcode,
            LocalSessionProjectionGate.Serialize(new PreBakalStartHandler(runtime)));

        yield return GameRoute(
            Client110LegionPreBakalPackets.PartyMovieSkipOpcode,
            LocalSessionProjectionGate.Serialize(new PartyMovieSkipHandler(runtime)));
    }

    private static KeyValuePair<RouteKey, IFrameHandler> GameRoute(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private static ValueTask SendAckFrameAsync(RouteContext context, ushort opcode, ushort sequence, byte[] wireBody, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, wireBody), token);

    private static ValueTask SendNoticeFrameAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    // -------------------------------------------------------------------------
    // Per-Character Thread-Safe State Machine
    // -------------------------------------------------------------------------

    private readonly record struct CharacterKey(string Account, ushort CharacterId);
    private readonly record struct SyncStamp(Guid SessionId, ushort CharacterId, int ChannelType);

    private sealed class RuntimeState(
        Client110LegionBakalCatalog catalog,
        bool strictGates,
        Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? rewardGranter,
        ILocalItemTemplates? itemTemplates,
        Func<DateTimeOffset> clock,
        Action<IEnumerable<uint>>? prepareItems,
        ImmutableArray<ushort> openEventIds,
        LocalPartyWorld? parties,
        int preBakalStartCountdownMs = 0,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        Func<RouteContext, ushort, uint, CancellationToken, ValueTask>? onContentCleared = null,
        IClient110DumplingHouseStore? dumplings = null)
    {
        public IClient110DumplingHouseStore? Dumplings { get; } = dumplings;
        public Client110LegionBakalCatalog Catalog { get; } = catalog;
        public bool StrictGates { get; } = strictGates;
        public Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? RewardGranter { get; } = rewardGranter;
        public ILocalItemTemplates? ItemTemplates { get; } = itemTemplates;
        public Func<DateTimeOffset> Clock { get; } = clock;
        public Action<IEnumerable<uint>>? PrepareItems { get; } = prepareItems;
        public ImmutableArray<ushort> OpenEventIds { get; } = openEventIds;
        public LocalPartyWorld? Parties { get; } = parties;
        public int PreBakalStartCountdownMs { get; } = preBakalStartCountdownMs;
        public Func<LocalBattlePassDefinition?>? BattlePass { get; } = battlePass;
        public Func<RouteContext, ushort, uint, CancellationToken, ValueTask>? OnContentCleared { get; } = onContentCleared;
        public object PrepareLock { get; } = new();

        private readonly ConcurrentDictionary<CharacterKey, CharacterContentState> _states = new();
        private readonly Dictionary<Guid, CharacterContentState> _partyStates = new();
        private readonly ConcurrentDictionary<Guid, SyncStamp> _channelSyncStamps = new();

        public CharacterContentState GetOrCreateState(string account, ushort characterId)
        {
            var state = _states.GetOrAdd(new CharacterKey(account, characterId), _ => new CharacterContentState(Catalog, StrictGates));
            state.EnsureWeeklyReset(CurrentWeekKey());
            return state;
        }

        public CharacterContentState GetOrCreatePartyState(Guid generation)
        {
            CharacterContentState state;
            lock (_partyStates)
            {
                if (!_partyStates.TryGetValue(generation, out state!))
                {
                    foreach (var stale in _partyStates.Keys.Where(key => !Parties!.ContainsGeneration(key)).ToArray())
                        _partyStates.Remove(stale);

                    state = new CharacterContentState(Catalog, StrictGates);
                    _partyStates.Add(generation, state);
                }
            }

            state.EnsureWeeklyReset(CurrentWeekKey());
            return state;
        }

        public bool ShouldPushInitialChannelSync(Guid sessionId, ushort characterId, int channelType)
        {
            var stamp = new SyncStamp(sessionId, characterId, channelType);
            if (_channelSyncStamps.TryGetValue(sessionId, out var existing) && existing == stamp)
                return false;
            _channelSyncStamps[sessionId] = stamp;
            return true;
        }

        public void InvalidateChannelSync(Guid sessionId)
            => _channelSyncStamps.TryRemove(sessionId, out _);

        public long CurrentWeekKey()
        {
            // DNF 周常刷新：UTC+8 周四 06:00（等价于 UTC 周三 22:00）
            var shifted = Clock().ToUniversalTime().AddHours(2);
            int daysSinceThursday = ((int)shifted.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
            var weekStart = shifted.Date.AddDays(-daysSinceThursday);
            return weekStart.Ticks;
        }
    }

    private sealed class CharacterContentState
    {
        public object SyncRoot { get; } = new();
        public long WeekKey { get; private set; }

        // --- Ispins (81, 0x65) ---
        public uint IspinsState { get; set; } = LegionContentStateIdle;
        public uint IspinsSubState { get; set; }
        public int IspinsPhaseIndex { get; set; }
        public short IspinsSelectedOper { get; set; } = -1;
        public short IspinsSelectedCardId { get; set; } = -1;
        public short IspinsUsedReroll { get; set; }
        public bool IspinsOperPromptArmed { get; set; }
        public uint IspinsOperSelectDeadlineUnix { get; set; }
        public HashSet<Guid> IspinsOperPromptDeliveredSessions { get; } = [];
        public (short OperIndex, short OperParam)[] IspinsOperCards { get; } =
        [
            IspinsOperationPools[0][0],
            IspinsOperationPools[1][0],
            IspinsOperationPools[2][0]
        ];
        private int _ispinsCardRollCursor;
        public ushort IspinsWeeklyEntryUsed { get; set; }
        public ushort[] IspinsPhaseRewardUsed { get; } = new ushort[4];
        public int[] IspinsDragonStates { get; } = new int[4]; // 0=未击杀, 1=进行中, 2=已击杀
        public DateTimeOffset? IspinsStartedAtUtc { get; set; }
        public uint IspinsActiveDungeonId { get; set; }
        public uint IspinsRunCounter { get; set; }

        // --- Dimension Cloister (84, 0x66) ---
        public uint CloisterState { get; set; } = LegionContentStateIdle;
        public uint CloisterSubState { get; set; }
        public int CloisterPhaseIndex { get; set; }
        public short CloisterSelectedOper { get; set; } = -1;
        public short CloisterSelectedCardId { get; set; } = -1;
        public short CloisterUsedRetry { get; set; }
        public ushort CloisterUsedReroll { get; set; }
        public bool CloisterOperPromptArmed { get; set; }
        public uint CloisterOperSelectDeadlineUnix { get; set; }
        public HashSet<Guid> CloisterOperPromptDeliveredSessions { get; } = [];
        public (short OperIndex, short OperParam)[] CloisterOperCards { get; } =
        [
            CloisterOperationPools[0][0],
            CloisterOperationPools[1][0],
            CloisterOperationPools[2][0],
            CloisterOperationPools[3][0]
        ];
        private int _cloisterCardRollCursor;
        public ushort CloisterWeeklyEntryUsed { get; set; }
        public ushort[] CloisterPhaseRewardUsed { get; } = new ushort[4];
        public int[] CloisterBossStates { get; } = new int[5]; // 0=未击杀, 1=进行中, 2=已击杀
        public short[] CloisterWeeklyBossOrder { get; }
        public DateTimeOffset? CloisterStartedAtUtc { get; set; }
        public uint CloisterActiveDungeonId { get; set; }
        public uint CloisterRunCounter { get; set; }

        // --- Dusky Island (91, 0x67) ---
        public uint DuskyState { get; set; } = LegionContentStateIdle;
        public uint DuskySubState { get; set; }
        public int DuskyPhaseIndex { get; set; }
        public short DuskySelectedOper { get; set; } = -1;
        public short DuskySelectedCardId { get; set; } = -1;
        public short DuskyUsedRetry { get; set; }
        public ushort DuskyUsedReroll { get; set; }
        public bool DuskyOperPromptArmed { get; set; }
        public uint DuskyOperSelectDeadlineUnix { get; set; }
        public HashSet<Guid> DuskyOperPromptDeliveredSessions { get; } = [];
        public (short OperIndex, short OperParam)[] DuskyOperCards { get; } =
        [
            DuskyOperationPools[0][0],
            DuskyOperationPools[1][0],
            DuskyOperationPools[2][0],
            DuskyOperationPools[3][0]
        ];
        public (short OperIndex, short OperParam)[] DuskyStageSelectedCards { get; } = new (short, short)[3];
        private int _duskyCardRollCursor;
        public ushort DuskyWeeklyEntryUsed { get; set; }
        public ushort[] DuskyPhaseRewardUsed { get; } = new ushort[4];
        public int[] DuskyBossStates { get; } = new int[3]; // 0=未击杀, 1=进行中, 2=已击杀
        public DateTimeOffset? DuskyStartedAtUtc { get; set; }
        public uint DuskyActiveDungeonId { get; set; }
        public uint DuskyRunCounter { get; set; }

        // --- Machine Revolution: Pre-Bakal (82, 100003219) ---
        public uint PreBakalState { get; set; } = PreBakalStateIdle;
        public uint PreBakalSubState { get; set; }
        public uint PreBakalCountdownSeconds { get; set; }
        public CancellationTokenSource? PreBakalStartCountdownCts { get; set; }
        public GameSession? PreBakalSoloCountdownOwner { get; set; }
        public DateTimeOffset? PreBakalStartedAtUtc { get; set; }
        public uint PreBakalMoraleGauge { get; set; }
        public int PreBakalReviveCoinsUsed { get; set; }
        public int PreBakalReviveCoins { get; set; }
        public int PreBakalHiddenCompleted { get; set; }
        public int PreBakalMoveSteps { get; set; }
        public int PreBakalRetreatCount { get; set; }
        public int PreBakalAutoReviveUsed { get; set; }
        public uint PreBakalReenterCooldownEndUnix { get; set; }
        public ushort PreBakalWeeklyEntryUsed { get; set; }
        public bool PreBakalWeeklyRewardClaimed { get; set; }
        public bool PreBakalClearRewardSent { get; set; }
        public uint PreBakalRunCounter { get; set; }
        public Client110PreBakalCell[] PreBakalMaze { get; } = new Client110PreBakalCell[49];
        public byte[] PreBakalDragonStates { get; } = new byte[3];      // 0=存活, 1=交战, 2=已击杀
        public uint[] PreBakalDragonHp { get; } = [10000u, 10000u, 10000u];
        public uint[] PreBakalLocalGauges { get; } = new uint[3];       // 原生范围 0..3 ([Electric Power] [max gauge] 3)
        public byte[] PreBakalDragonExtraFlags { get; } = new byte[3];
        public bool[] PreBakalNamedAlive { get; } = new bool[3];
        public (byte X, byte Y)[] PreBakalNamedPos { get; } = new (byte X, byte Y)[3];
        public bool[] PreBakalBruteAlive { get; } = new bool[3];
        public int[] PreBakalBruteOrbitIndex { get; } = new int[3];
        public (byte X, byte Y)[] PreBakalBrutePos { get; } = new (byte X, byte Y)[3];
        public bool[] PreBakalHiddenSpawned { get; } = new bool[3];
        public bool[] PreBakalHiddenAlive { get; } = new bool[3];
        public (byte X, byte Y)[] PreBakalHiddenPos { get; } = new (byte X, byte Y)[3];
        public Dictionary<string, int> PreBakalMemberDragonKills { get; } = new(StringComparer.Ordinal);

        // --- Settlement Deduplication & Pending Safe Town Mail Grants ---
        public Guid ActivePartyRunToken { get; set; }
        public Guid ManagedEntryAttempt { get; set; }
        public Guid LastSettledRunId { get; set; }
        public Guid LastClearNoticeRunId { get; set; }
        public byte[]? LastBasicRewardNotice { get; set; }
        public byte[]? LastAdditionalRewardNotice { get; set; }
        public byte[]? LastCloisterOperRewardNotice { get; set; }
        public byte[]? LastPreBakalRewardNotice { get; set; }
        public Queue<Client110LegionRewardGrant> PendingRewards { get; } = new();

        // --- Per-Session Created Rooms For [individual map movement] Legion Runs (Ispins / Dimension Cloister) ---
        public Guid ActiveIndividualRunId { get; set; }
        public Dictionary<Guid, HashSet<(byte X, byte Y)>> CreatedRoomsBySession { get; } = [];

        public void ResetCreatedRoomsForRun(Guid runId, (byte X, byte Y)? initialRoom, IEnumerable<Guid> memberSessionIds)
        {
            ActiveIndividualRunId = runId;
            CreatedRoomsBySession.Clear();
            if (initialRoom is { } room)
            {
                foreach (Guid sid in memberSessionIds)
                    CreatedRoomsBySession[sid] = [room];
            }
        }

        public bool IsRoomCreatedForSession(Guid sessionId, byte x, byte y)
            => CreatedRoomsBySession.TryGetValue(sessionId, out var set) && set.Contains((x, y));

        public void MarkRoomCreatedForSession(Guid sessionId, byte x, byte y)
        {
            if (!CreatedRoomsBySession.TryGetValue(sessionId, out var set))
            {
                set = [];
                CreatedRoomsBySession[sessionId] = set;
            }
            set.Add((x, y));
        }

        public CharacterContentState(Client110LegionBakalCatalog catalog, bool strictGates = false)
        {
            CloisterWeeklyBossOrder = [.. catalog.DimensionCloister.DefaultWeeklyBossOrder];
            ResetPreBakalBoard(catalog.PreBakal, strictGates);
        }

        public bool AreAllCloisterBossesCleared()
        {
            for (int i = 0; i < 3; i++)
            {
                short bossIdx = CloisterWeeklyBossOrder[i];
                if (bossIdx is < 0 or >= 5)
                    bossIdx = (short)i;
                if (CloisterBossStates[bossIdx] < 2)
                    return false;
            }
            return true;
        }

        public void ResetIspinsRun()
        {
            ManagedEntryAttempt = Guid.Empty;
            IspinsState = LegionContentStateIdle;
            IspinsSubState = 0;
            IspinsPhaseIndex = 0;
            IspinsSelectedOper = -1;
            IspinsSelectedCardId = -1;
            IspinsUsedReroll = 0;
            IspinsOperPromptArmed = false;
            IspinsOperSelectDeadlineUnix = 0;
            IspinsOperPromptDeliveredSessions.Clear();
            IspinsActiveDungeonId = 0;
            IspinsStartedAtUtc = null;
            Array.Clear(IspinsDragonStates);
            RollIspinsOperCards();
        }

        public void ResetCloisterRun()
        {
            ManagedEntryAttempt = Guid.Empty;
            CloisterState = LegionContentStateIdle;
            CloisterSubState = 0;
            CloisterPhaseIndex = 0;
            CloisterSelectedOper = -1;
            CloisterSelectedCardId = -1;
            CloisterUsedRetry = 0;
            CloisterUsedReroll = 0;
            CloisterOperPromptArmed = false;
            CloisterOperSelectDeadlineUnix = 0;
            CloisterOperPromptDeliveredSessions.Clear();
            CloisterActiveDungeonId = 0;
            CloisterStartedAtUtc = null;
            Array.Clear(CloisterBossStates);
            RollCloisterOperCards();
        }

        public void ResetDuskyRun()
        {
            ManagedEntryAttempt = Guid.Empty;
            DuskyState = LegionContentStateIdle;
            DuskySubState = 0;
            DuskyPhaseIndex = 0;
            DuskySelectedOper = -1;
            DuskySelectedCardId = -1;
            DuskyUsedRetry = 0;
            DuskyUsedReroll = 0;
            DuskyOperPromptArmed = false;
            DuskyOperSelectDeadlineUnix = 0;
            DuskyOperPromptDeliveredSessions.Clear();
            DuskyActiveDungeonId = 0;
            DuskyStartedAtUtc = null;
            Array.Clear(DuskyBossStates);
            Array.Clear(DuskyStageSelectedCards);
            RollDuskyOperCards(0);
        }

        public void RollCloisterOperCards()
        {
            int seed = unchecked(++_cloisterCardRollCursor);
            for (int pool = 0; pool < 3; pool++)
            {
                var candidates = CloisterOperationPools[pool];
                CloisterOperCards[pool] = candidates[(seed + pool) % candidates.Length];
            }
            CloisterOperCards[3] = CloisterOperationPools[3][0];
        }

        public void RollDuskyOperCards(int phaseIndex)
        {
            int seed = unchecked(++_duskyCardRollCursor);
            for (int pool = 0; pool < 3; pool++)
            {
                var candidates = DuskyOperationPools[pool];
                DuskyOperCards[pool] = candidates[(seed + pool) % candidates.Length];
            }
            var liberationPool = DuskyOperationPools[3];
            DuskyOperCards[3] = liberationPool[Math.Clamp(phaseIndex, 0, liberationPool.Length - 1)];
        }

        public bool ResetFinishedLegionIfNeeded(
            int channelType,
            Client110LegionBakalCatalog catalog,
            bool preservePreBakalRewardWindow = false,
            bool strictGates = false)
        {
            if (channelType == catalog.Ispins.ChannelType
                && (IspinsState == LegionContentStateFinished || (IspinsState == LegionContentStateIdle && IspinsDragonStates.Any(s => s != 0))))
            {
                ResetIspinsRun();
                return true;
            }
            if (channelType == catalog.DimensionCloister.ChannelType
                && (CloisterState == LegionContentStateFinished || (CloisterState == LegionContentStateIdle && CloisterBossStates.Any(s => s != 0))))
            {
                ResetCloisterRun();
                return true;
            }
            if (channelType == catalog.DuskyIsland.ChannelType
                && (DuskyState == LegionContentStateFinished || (DuskyState == LegionContentStateIdle && DuskyBossStates.Any(s => s != 0))))
            {
                ResetDuskyRun();
                return true;
            }
            if (channelType == catalog.PreBakal.ChannelType
                && PreBakalState is PreBakalStateCleared or PreBakalStateReward)
            {
                if (preservePreBakalRewardWindow)
                {
                    if (PreBakalState == PreBakalStateCleared)
                    {
                        PreBakalState = PreBakalStateReward;
                        PreBakalSubState = PreBakalSubStateVictory;
                        return true;
                    }
                    return false;
                }
                PreBakalState = PreBakalStateIdle;
                PreBakalSubState = 0;
                PreBakalStartedAtUtc = null;
                ResetPreBakalBoard(catalog.PreBakal, strictGates);
                return true;
            }
            return false;
        }

        public void RollIspinsOperCards()
        {
            int cursor = ++_ispinsCardRollCursor;
            for (int pool = 0; pool < 3; pool++)
            {
                var candidates = IspinsOperationPools[pool];
                IspinsOperCards[pool] = candidates[(cursor + pool) % candidates.Length];
            }
            IspinsSelectedCardId = -1;
        }

        public void EnsureWeeklyReset(long weekKey)
        {
            lock (SyncRoot)
            {
                if (WeekKey == weekKey)
                    return;

                WeekKey = weekKey;
                IspinsWeeklyEntryUsed = 0;
                Array.Clear(IspinsPhaseRewardUsed);
                ResetIspinsRun();

                CloisterWeeklyEntryUsed = 0;
                Array.Clear(CloisterPhaseRewardUsed);
                ResetCloisterRun();

                DuskyWeeklyEntryUsed = 0;
                Array.Clear(DuskyPhaseRewardUsed);
                ResetDuskyRun();

                PreBakalWeeklyEntryUsed = 0;
                PreBakalWeeklyRewardClaimed = false;
            }
        }

        public void CancelPreBakalStartCountdownLocked()
        {
            if (PreBakalStartCountdownCts is { } cts)
            {
                PreBakalStartCountdownCts = null;
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
            PreBakalCountdownSeconds = 0;
            PreBakalSoloCountdownOwner = null;
        }

        public void ResetPreBakalBoard(Client110PreBakalCatalog cfg, bool strictGates = false)
        {
            ManagedEntryAttempt = Guid.Empty;
            CancelPreBakalStartCountdownLocked();
            // DNF.exe 0xe1cb18..0xe1cc43 原生 4B 语义：
            // byte[0]=Cleared(0未清/1已清), byte[1]=NamedId(1..3), byte[2]=BruteId(1..3), byte[3]=HiddenId(1..3)。
            // 三龙本体格 (2,1)/(5,3)/(2,5) 由 MachineRevolution.cos 自动识别，只需 byte[0]=0 即注册 map[(3, 1..3)]；
            // 大本营 (0,3) 标记为已清 (1,0,0,0)；非龙域格与三龙本体格严禁写非零 byte[1..3]，防止客户端 0xe296ea 越界闪退！
            for (int i = 0; i < 49; i++)
                PreBakalMaze[i] = Client110PreBakalCell.Empty;

            PreBakalMaze[3 * 7 + 0] = new Client110PreBakalCell(RoomState: 1, MonsterOrBuffType: 0, IsClearedOrVisited: 0, SpecialFlag: 0);

            Array.Clear(PreBakalDragonStates);
            PreBakalDragonHp[0] = 10000u;
            PreBakalDragonHp[1] = 10000u;
            PreBakalDragonHp[2] = 10000u;
            // MachineRevolution.cos [random local gauge] 0 1 1（原生范围 0..3）
            PreBakalLocalGauges[0] = 0u;
            PreBakalLocalGauges[1] = 1u;
            PreBakalLocalGauges[2] = 1u;
            Array.Clear(PreBakalDragonExtraFlags);
            PreBakalMoraleGauge = 0;
            PreBakalHiddenCompleted = 0;
            PreBakalMoveSteps = 0;
            PreBakalRetreatCount = 0;
            PreBakalAutoReviveUsed = 0;
            PreBakalReenterCooldownEndUnix = 0;
            PreBakalReviveCoinsUsed = 0;
            PreBakalReviveCoins = strictGates ? cfg.BaseReviveCoins : cfg.MaxReviveCoins;
            PreBakalClearRewardSent = false;
            PreBakalMemberDragonKills.Clear();

            // 在 3 个龙域的安全外围格刷新三龙女 (NamedId=1..3) 与游荡暴龙王兵团 (BruteId=1..3)；
            // 隐藏目标 (HiddenId=1..3) 按 PVF [set hidden object monster die] 在对应龙女被击杀后刷出。
            for (int z = 0; z < 3; z++)
            {
                var outer = PreBakalZoneOuterCells[z];
                PreBakalNamedAlive[z] = true;
                PreBakalNamedPos[z] = outer[0];
                PreBakalBruteAlive[z] = true;
                PreBakalBruteOrbitIndex[z] = 3;
                PreBakalBrutePos[z] = outer[3];
                PreBakalHiddenSpawned[z] = false;
                PreBakalHiddenAlive[z] = false;
                PreBakalHiddenPos[z] = outer[1];
            }

            RebuildPreBakalMazeMarkers();
        }

        public void RebuildPreBakalMazeMarkers()
        {
            // 先清空所有格子的 byte[1..3]，仅保留 byte[0] (Cleared)
            for (int i = 0; i < 49; i++)
            {
                byte cleared = PreBakalMaze[i].RoomState;
                PreBakalMaze[i] = new Client110PreBakalCell(cleared, 0, 0, 0);
            }

            for (int z = 0; z < 3; z++)
            {
                if (PreBakalDragonStates[z] >= 2)
                    continue;
                byte regionId = (byte)(z + 1);

                if (PreBakalNamedAlive[z] && IsSafePreBakalZoneOuterCell(z, PreBakalNamedPos[z]))
                {
                    int idx = PreBakalNamedPos[z].Y * 7 + PreBakalNamedPos[z].X;
                    if (PreBakalMaze[idx].RoomState == 0)
                        PreBakalMaze[idx] = PreBakalMaze[idx] with { MonsterOrBuffType = regionId };
                }

                if (PreBakalBruteAlive[z] && IsSafePreBakalZoneOuterCell(z, PreBakalBrutePos[z]))
                {
                    int idx = PreBakalBrutePos[z].Y * 7 + PreBakalBrutePos[z].X;
                    if (PreBakalMaze[idx].RoomState == 0)
                        PreBakalMaze[idx] = PreBakalMaze[idx] with { IsClearedOrVisited = regionId };
                }

                if (PreBakalHiddenAlive[z] && IsSafePreBakalZoneOuterCell(z, PreBakalHiddenPos[z]))
                {
                    int idx = PreBakalHiddenPos[z].Y * 7 + PreBakalHiddenPos[z].X;
                    if (PreBakalMaze[idx].RoomState == 0)
                        PreBakalMaze[idx] = PreBakalMaze[idx] with { SpecialFlag = regionId };
                }
            }
        }

        private static bool IsSafePreBakalZoneOuterCell(int zoneIndex, (byte X, byte Y) pos)
        {
            if (zoneIndex is < 0 or >= 3)
                return false;
            var outer = PreBakalZoneOuterCells[zoneIndex];
            for (int i = 0; i < outer.Length; i++)
            {
                if (outer[i].X == pos.X && outer[i].Y == pos.Y)
                    return true;
            }
            return false;
        }

        public bool MarkPreBakalRoomCleared(int x, int y)
        {
            if (x is < 0 or >= 7 || y is < 0 or >= 7)
                return false;
            int idx = y * 7 + x;
            if (PreBakalMaze[idx].RoomState != 0)
                return false;
            PreBakalMaze[idx] = new Client110PreBakalCell(RoomState: 1, MonsterOrBuffType: 0, IsClearedOrVisited: 0, SpecialFlag: 0);
            return true;
        }

        public ImmutableArray<(byte X, byte Y)> MarkPreBakalDragonZoneCleared(int dragonIndex)
        {
            // 与 MachineRevolution.cos [local layout] [clear on kill] z/k/h 3x3 区域严格一致
            (int minX, int maxX, int minY, int maxY) = dragonIndex switch
            {
                0 => (1, 3, 0, 2), // z/Z 邪龙区域
                1 => (4, 6, 2, 4), // k/K 冰龙区域
                2 => (1, 3, 4, 6), // h/H 狂龙区域
                _ => (0, -1, 0, -1)
            };
            var builder = ImmutableArray.CreateBuilder<(byte X, byte Y)>(9);
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    PreBakalMaze[y * 7 + x] = new Client110PreBakalCell(RoomState: 1, MonsterOrBuffType: 0, IsClearedOrVisited: 0, SpecialFlag: 0);
                    builder.Add(((byte)x, (byte)y));
                }
            }
            if (dragonIndex is >= 0 and < 3)
            {
                PreBakalNamedAlive[dragonIndex] = false;
                PreBakalBruteAlive[dragonIndex] = false;
                PreBakalHiddenAlive[dragonIndex] = false;
            }
            return builder.ToImmutable();
        }

        public ImmutableArray<(byte X, byte Y)> GetPreBakalClearedRoomsSnapshot()
        {
            var builder = ImmutableArray.CreateBuilder<(byte X, byte Y)>();
            for (byte y = 0; y < 7; y++)
            {
                for (byte x = 0; x < 7; x++)
                {
                    if (PreBakalMaze[y * 7 + x].RoomState != 0)
                        builder.Add((x, y));
                }
            }
            return builder.ToImmutable();
        }

        public void AdvancePreBakalOnRoomMove(byte x, byte y, Client110PreBakalCatalog cfg)
        {
            for (int i = 0; i < cfg.ThreeDragons.Length && i < 3; i++)
            {
                var d = cfg.ThreeDragons[i];
                if (d.MazeX == x && d.MazeY == y && PreBakalDragonStates[i] == 0)
                    PreBakalDragonStates[i] = 1;
            }

            PreBakalMoveSteps++;

            // 暴龙王兵团（Brute）按 PVF [brute random move time] 在本龙域未清外围格内安全游荡
            for (int z = 0; z < 3; z++)
            {
                if (!PreBakalBruteAlive[z] || PreBakalDragonStates[z] >= 2 || PreBakalBrutePos[z] == (x, y))
                    continue;
                var outer = PreBakalZoneOuterCells[z];
                for (int step = 1; step <= outer.Length; step++)
                {
                    int nextOrbit = (PreBakalBruteOrbitIndex[z] + step) % outer.Length;
                    var cand = outer[nextOrbit];
                    if (PreBakalMaze[cand.Y * 7 + cand.X].RoomState == 0)
                    {
                        PreBakalBruteOrbitIndex[z] = nextOrbit;
                        PreBakalBrutePos[z] = cand;
                        break;
                    }
                }
            }

            // 地域能量（Electric Power）按步数推进至国服原生上限 3（仅未击杀龙增长；击杀龙女会清零）
            if (PreBakalMoveSteps % 3 == 0)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (PreBakalDragonStates[i] < 2 && PreBakalLocalGauges[i] < PreBakalMaxLocalGauge)
                        PreBakalLocalGauges[i]++;
                }
            }

            RebuildPreBakalMazeMarkers();
        }

        public ImmutableArray<LocalDungeonMonster> GetPreBakalRoomMonsters(byte x, byte y)
        {
            var monsters = ImmutableArray.CreateBuilder<LocalDungeonMonster>(2);
            for (int z = 0; z < 3; z++)
            {
                if (PreBakalDragonStates[z] >= 2)
                    continue;
                if (PreBakalBruteAlive[z] && PreBakalBrutePos[z] == (x, y))
                    monsters.Add(new LocalDungeonMonster(PreBakalBruteMonsterCodes[z], 140, Type: 0)
                    { NativeSpawnIndex = 10000u });
                if (PreBakalHiddenAlive[z] && PreBakalHiddenPos[z] == (x, y))
                    monsters.Add(new LocalDungeonMonster(PreBakalHiddenMonsterCodes[z], 140, Type: 0)
                    { NativeSpawnIndex = 10001u });
            }
            return monsters.ToImmutable();
        }

        public bool SyncPreBakalProgressFromRun(LocalDungeonState run, Client110PreBakalCatalog cfg)
            => ApplyPreBakalKillProgress(run, cfg, killedMonsterCode: null, out _, out _, out _);

        public bool ApplyPreBakalKillProgress(
            LocalDungeonState run,
            Client110PreBakalCatalog cfg,
            uint? killedMonsterCode,
            out int newlyKilledDragons,
            out bool triggerAutoRevive,
            out ImmutableArray<(byte X, byte Y)> newlyClearedZoneRooms)
        {
            bool changed = false;
            newlyKilledDragons = 0;
            triggerAutoRevive = false;
            var zoneRoomsBuilder = ImmutableArray.CreateBuilder<(byte X, byte Y)>();

            // Only a committed death of the generated target advances its objective.
            // Clearing ordinary trash at a marked coordinate is not a target kill.
            for (int z = 0; z < 3; z++)
            {
                if (PreBakalDragonStates[z] >= 2)
                    continue;

                if (PreBakalNamedAlive[z]
                    && killedMonsterCode == PreBakalNamedMonsterCodes[z])
                {
                    PreBakalNamedAlive[z] = false;
                    PreBakalLocalGauges[z] = 0u; // [set electric gauge monster die] 清零对应地域能量
                    triggerAutoRevive = true;    // 守门将击杀触发 30% 自动复活
                    changed = true;

                    // [set hidden object monster die] 击杀龙女后在本龙域未清安全外围格刷出隐藏目标
                    if (!PreBakalHiddenSpawned[z])
                    {
                        var outer = PreBakalZoneOuterCells[z];
                        (byte X, byte Y)? spawnCell = null;
                        for (int k = 0; k < outer.Length; k++)
                        {
                            var cand = outer[k];
                            if ((run.Room is not { } activeRoom || cand != (activeRoom.X, activeRoom.Y))
                                && !run.ClearedRooms.Contains(cand) && PreBakalMaze[cand.Y * 7 + cand.X].RoomState == 0)
                            {
                                spawnCell = cand;
                                break;
                            }
                        }
                        if (spawnCell is { } cell)
                        {
                            PreBakalHiddenSpawned[z] = true;
                            PreBakalHiddenAlive[z] = true;
                            PreBakalHiddenPos[z] = cell;
                        }
                    }
                }

                if (PreBakalBruteAlive[z]
                    && killedMonsterCode == PreBakalBruteMonsterCodes[z])
                {
                    PreBakalBruteAlive[z] = false;
                    if (PreBakalLocalGauges[z] > 0u)
                        PreBakalLocalGauges[z]--;
                    changed = true;
                }

                if (PreBakalHiddenAlive[z]
                    && killedMonsterCode == PreBakalHiddenMonsterCodes[z])
                {
                    PreBakalHiddenAlive[z] = false;
                    PreBakalHiddenCompleted++;
                    // [Morale gauge] +1 (0..3 -> +3%/+5%/+10% 攻强) + [kill coin bonus] 复活币上限 +1 (最高 4)
                    if (PreBakalMoraleGauge < (uint)cfg.MoraleMax)
                        PreBakalMoraleGauge++;
                    if (PreBakalReviveCoins < cfg.MaxReviveCoins)
                        PreBakalReviveCoins++;
                    changed = true;
                }
            }

            // 2. 同步普通已清房间格
            foreach (var (rx, ry) in run.ClearedRooms)
            {
                if (MarkPreBakalRoomCleared(rx, ry))
                    changed = true;
            }

            // 3. 判定三龙击杀：置 DragonState=2 / HP=0 / 地域能量归零 / 整片 3x3 龙域清空 / 触发自动复活
            for (int i = 0; i < cfg.ThreeDragons.Length && i < 3; i++)
            {
                var d = cfg.ThreeDragons[i];
                if (PreBakalDragonStates[i] < 2
                    && (killedMonsterCode == PreBakalDragonMonsterCodes[i]
                        || run.ClearedRooms.Contains((d.MazeX, d.MazeY))))
                {
                    PreBakalDragonStates[i] = 2;
                    PreBakalDragonHp[i] = 0;
                    PreBakalLocalGauges[i] = 0;
                    var clearedZone = MarkPreBakalDragonZoneCleared(i);
                    zoneRoomsBuilder.AddRange(clearedZone);
                    newlyKilledDragons++;
                    triggerAutoRevive = true;
                    changed = true;
                }
            }

            if (changed)
                RebuildPreBakalMazeMarkers();

            newlyClearedZoneRooms = zoneRoomsBuilder.ToImmutable();
            return changed;
        }

        public bool AreAllPreBakalDragonsKilled() => CountPreBakalDragonsKilled() >= 3;

        public int CountPreBakalDragonsKilled()
        {
            int count = 0;
            for (int i = 0; i < PreBakalDragonStates.Length; i++)
            {
                if (PreBakalDragonStates[i] >= 2)
                    count++;
            }
            return count;
        }
    }

    // -------------------------------------------------------------------------
    // Channel / Context Helpers
    // -------------------------------------------------------------------------

    private static int ResolveActiveChannelType(RouteContext context)
    {
        if (context.Session.Snapshot.Get<LocalChannelState>() is { SpecialChannelId: > 0 } channelState)
            return channelState.SpecialChannelId;
        return context.ChannelId;
    }

    private static bool TryGetCharacter(RouteContext context, out LocalAccountSnapshot account, out LocalCharacter character)
    {
        var snap = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (snap is { Selected: { } selected } && LocalEntryRules.Owns(snap, context.Session.Id))
        {
            account = snap;
            character = selected;
            return true;
        }

        account = null!;
        character = null!;
        return false;
    }

    private static uint ResolveLegionType(uint requested, int channelType, Client110LegionBakalCatalog catalog)
    {
        if (requested is (uint)Client110LegionType.Ispins or (uint)Client110LegionType.DimensionCloister or (uint)Client110LegionType.DuskyIsland)
            return requested;
        if (channelType == catalog.Ispins.ChannelType)
            return (uint)Client110LegionType.Ispins;
        if (channelType == catalog.DimensionCloister.ChannelType)
            return (uint)Client110LegionType.DimensionCloister;
        if (channelType == catalog.DuskyIsland.ChannelType)
            return (uint)Client110LegionType.DuskyIsland;
        return (uint)Client110LegionType.None;
    }

    private static bool IsInManagedDungeon(RouteContext context, Client110LegionBakalCatalog catalog, out uint dungeonId)
    {
        var run = context.Session.Snapshot.Get<LocalDungeonState>();
        if (run is { Phase: not LocalDungeonPhase.Idle })
        {
            uint id = run.Definition?.Id ?? run.RequestedDungeon;
            if (id != 0 && (catalog.Ispins.IsLegionDungeon(id) || catalog.DimensionCloister.IsCloisterDungeon(id)
                || catalog.DuskyIsland.IsDuskyDungeon(id) || id == catalog.PreBakal.DungeonId))
            {
                dungeonId = id;
                return true;
            }
        }

        dungeonId = 0;
        return false;
    }

    // -------------------------------------------------------------------------
    // Party Scope & Multi-Member Synchronization Helpers
    // -------------------------------------------------------------------------

    private sealed record LegionPartyMemberContext(
        byte Slot,
        RouteContext Context,
        LocalAccountSnapshot Account,
        LocalCharacter Character,
        CharacterContentState OwnState);

    private sealed record LegionPartyScope(
        LocalPartyRoster? Roster,
        byte LeaderSlot,
        bool IsSenderLeader,
        CharacterContentState AuthoritativeState,
        List<LegionPartyMemberContext> OnlineMembers)
    {
        public bool IsMultiMemberParty => Roster is { Members.Length: > 1 };
    }

    private static LegionPartyScope ResolvePartyScope(
        RuntimeState runtime,
        RouteContext context,
        LocalAccountSnapshot account,
        LocalCharacter character)
    {
        var ownState = runtime.GetOrCreateState(account.Account, character.Id);
        if (runtime.Parties is { } parties
            && LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false) is { } identity
            && parties.For(identity) is { } roster)
        {
            var leaderMember = roster.Members.FirstOrDefault(m => m.Identity.Session.Id == roster.Leader);
            byte leaderSlot = leaderMember?.Slot ?? 0;
            var authoritativeState = runtime.GetOrCreatePartyState(roster.Generation);
            bool isSenderLeader = roster.Leader == context.Session.Id;

            var members = new List<LegionPartyMemberContext>(roster.Members.Length);
            foreach (var member in roster.Members.OrderBy(m => m.Slot))
            {
                if (member.Identity.Session == context.Session)
                {
                    members.Add(new(member.Slot, context, account, character, ownState));
                    continue;
                }

                var peer = context.OnlinePeer(member.Identity.Session.Id);
                if (peer is null || !peer.Session.Snapshot.Active || peer.ChannelId != context.ChannelId)
                    continue;
                var peerAccount = peer.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (peerAccount is not { Selected: { } peerChar }
                    || !member.Identity.IsCurrent(ready: false))
                    continue;
                var peerState = runtime.GetOrCreateState(peerAccount.Account, peerChar.Id);
                members.Add(new(member.Slot, peer, peerAccount, peerChar, peerState));
            }

            if (members.Count == 0)
                members.Add(new(0, context, account, character, ownState));

            return new LegionPartyScope(roster, leaderSlot, isSenderLeader, authoritativeState, members);
        }

        lock (ownState.SyncRoot)
        {
            if (ownState.PreBakalState == PreBakalStateStarting
                && ownState.PreBakalSoloCountdownOwner is { } previousOwner
                && previousOwner != context.Session && !previousOwner.Snapshot.Active)
            {
                ownState.CancelPreBakalStartCountdownLocked();
                ownState.PreBakalState = PreBakalStateIdle;
                ownState.PreBakalSubState = 0;
            }
        }

        return new LegionPartyScope(
            Roster: null,
            LeaderSlot: 0,
            IsSenderLeader: true,
            AuthoritativeState: ownState,
            OnlineMembers: [new(0, context, account, character, ownState)]);
    }

    private static uint ComputeOperSelectDeadlineUnix(Func<DateTimeOffset> clock, uint limitSeconds)
        => checked((uint)Math.Max(0L, clock().ToUnixTimeSeconds() + limitSeconds));

    private static bool TryConsumeNextPhaseOperPromptLocked(
        CharacterContentState state,
        int channelType,
        Guid sessionId,
        RuntimeState runtime,
        out ushort operOpcode,
        out byte[]? operAckWire)
    {
        uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            if (state.IspinsState == LegionContentStateWaitOperSelect
                && state.IspinsOperPromptArmed
                && state.IspinsSelectedOper < 0
                && state.IspinsOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.IspinsOperSelectDeadlineUnix <= nowUnix)
                    state.IspinsOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, IspinsSelectLimitSeconds);
                ushort reroll = (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue);
                operOpcode = Client110LegionPreBakalPackets.IspinsOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2046(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.IspinsOperSelectDeadlineUnix,
                        field11: reroll));
                return true;
            }
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            if (state.CloisterState == LegionContentStateWaitOperSelect
                && state.CloisterOperPromptArmed
                && state.CloisterSelectedOper < 0
                && state.CloisterOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.CloisterOperSelectDeadlineUnix <= nowUnix)
                    state.CloisterOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, CloisterSelectLimitSeconds);
                operOpcode = Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2079(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.CloisterOperSelectDeadlineUnix,
                        field11: state.CloisterUsedReroll));
                return true;
            }
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            if (state.DuskyState == LegionContentStateWaitOperSelect
                && state.DuskyOperPromptArmed
                && state.DuskySelectedOper < 0
                && state.DuskyOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.DuskyOperSelectDeadlineUnix <= nowUnix)
                    state.DuskyOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, DuskySelectLimitSeconds);
                operOpcode = Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2142(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.DuskyOperSelectDeadlineUnix,
                        field11: state.DuskyUsedReroll));
                return true;
            }
        }

        operOpcode = 0;
        operAckWire = null;
        return false;
    }

    private static byte[] EncodeNoticeFrame(ushort opcode, ushort sequence, byte[] body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body);

    private static byte[] EncodeAckFrame(ushort opcode, ushort sequence, byte[] wireBody)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, wireBody);

    private static async ValueTask BroadcastAckToPartyAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort senderSequence,
        ushort opcode,
        byte[] wireBody,
        CancellationToken token,
        bool onlyInLobby = false)
    {
        foreach (var member in scope.OnlineMembers)
        {
            if (onlyInLobby && member.Context.Session != senderContext.Session
                && member.Context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                continue;

            if (member.Context.Session == senderContext.Session)
            {
                await SendAckFrameAsync(senderContext, opcode, senderSequence, wireBody, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                byte[] frame = EncodeAckFrame(opcode, 0, wireBody);
                enqueue([frame], () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask BroadcastNoticesToPartyAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        IReadOnlyList<(ushort Opcode, byte[] Body)> notices,
        CancellationToken token)
    {
        if (notices.Count == 0)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == senderContext.Session)
            {
                for (int i = 0; i < notices.Count; i++)
                    await SendNoticeFrameAsync(senderContext, notices[i].Opcode, sequence, notices[i].Body, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new byte[notices.Count][];
                for (int i = 0; i < notices.Count; i++)
                    frames[i] = EncodeNoticeFrame(notices[i].Opcode, 0, notices[i].Body);
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask BroadcastLegionPanelsAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        int channelType,
        RuntimeState runtime,
        CancellationToken token,
        (ushort Opcode, byte[] Body)? leadingNotice = null,
        bool onlyInLobby = false)
    {
        byte[]? panelNotice = null;
        ushort panelOpcode = 0;
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode;
            panelNotice = BuildNotice2263(scope.AuthoritativeState, runtime.Catalog);
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode;
            panelNotice = BuildNotice2322(scope.AuthoritativeState, runtime.Catalog);
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            panelOpcode = Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode;
            panelNotice = BuildNotice2468(scope.AuthoritativeState, runtime.Catalog);
        }

        foreach (var member in scope.OnlineMembers)
        {
            if (onlyInLobby && member.Context.Session != senderContext.Session
                && member.Context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                continue;

            byte[] n2262 = BuildNotice2262(member.OwnState, runtime.Catalog, runtime.StrictGates, scope.AuthoritativeState);
            if (member.Context.Session == senderContext.Session)
            {
                if (leadingNotice is { } lead)
                    await SendNoticeFrameAsync(senderContext, lead.Opcode, sequence, lead.Body, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, sequence, n2262, token);
                if (panelNotice is not null)
                    await SendNoticeFrameAsync(senderContext, panelOpcode, sequence, panelNotice, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new List<byte[]>(3);
                if (leadingNotice is { } lead)
                    frames.Add(EncodeNoticeFrame(lead.Opcode, 0, lead.Body));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, 0, n2262));
                if (panelNotice is not null)
                    frames.Add(EncodeNoticeFrame(panelOpcode, 0, panelNotice));
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static async ValueTask BroadcastPreBakalPanelsAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token,
        bool includeCounts = false,
        byte[]? clearRewardN2292 = null)
    {
        var (info2290, gauge2291) = BuildPreBakalNotices(scope.AuthoritativeState, runtime);
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == senderContext.Session)
            {
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
                if (includeCounts)
                    await SendPreBakalCountNoticesAsync(senderContext, sequence, member.OwnState, runtime, token);
                if (clearRewardN2292 is not null)
                    await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, sequence, clearRewardN2292, token);
                continue;
            }

            if (member.Context.TrySendBatch is { } enqueue)
            {
                var frames = new List<byte[]>(5)
                {
                    EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290),
                    EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291)
                };
                if (includeCounts)
                {
                    var (n537, n1434) = BuildPreBakalCountFrames(member.OwnState, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode, 0, n537));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode, 0, n1434));
                }
                if (clearRewardN2292 is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, clearRewardN2292));
                enqueue(frames, () => member.Context.Session.Snapshot.Active);
            }
        }
    }

    private static string BuildPreBakalMemberKey(LocalAccountSnapshot account, LocalCharacter character)
        => $"{account.Account}:{character.Id}";

    private static bool IsPreBakalTimedOutLocked(CharacterContentState state, RuntimeState runtime)
    {
        if (state.PreBakalState != PreBakalStateInProgress || state.PreBakalStartedAtUtc is not { } started)
            return false;
        long elapsed = (long)(runtime.Clock() - started).TotalSeconds;
        return elapsed >= runtime.Catalog.PreBakal.TimeLimitSeconds;
    }

    private static LocalCharacterView BuildPreBakalWaitingAreaActor(LocalCharacter character)
        => LocalEntryModule.View(character) with
        {
            Town = PreBakalWaitingTown,
            Area = PreBakalWaitingArea,
            X = PreBakalWaitingX,
            Y = PreBakalWaitingY,
            Direction = 0,
            AreaState = 0
        };

    private static async ValueTask SyncPreBakalClearedRoomsToPartyRunsAsync(
        LegionPartyScope scope,
        ImmutableArray<(byte X, byte Y)> rooms,
        bool markDungeonCleared,
        uint preBakalDungeonId,
        CancellationToken token)
    {
        if (rooms.IsDefaultOrEmpty && !markDungeonCleared)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            var memberSession = member.Context.Session;
            if (!memberSession.Snapshot.Active)
                continue;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                || dgnId != preBakalDungeonId)
                continue;
            try
            {
                await memberSession.SubmitAsync(new LocalDungeonSyncClearedRoomsCommand(rooms, markDungeonCleared), token);
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    private static async ValueTask TriggerPreBakalAutoReviveDeadPeersAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token)
    {
        var state = scope.AuthoritativeState;
        uint preBakalId = runtime.Catalog.PreBakal.DungeonId;

        foreach (var member in scope.OnlineMembers)
        {
            var memberSession = member.Context.Session;
            if (!memberSession.Snapshot.Active)
                continue;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId, Death: not null }
                || dgnId != preBakalId)
                continue;

            bool quotaAvailable;
            lock (state.SyncRoot)
            {
                quotaAvailable = state.PreBakalAutoReviveUsed < PreBakalAutoReviveMaxCount;
            }
            if (!quotaAvailable)
                break;

            try
            {
                var effect = await memberSession.SubmitAsync(new LocalPhaseRevivalCommand(member.Character.Id), token);
                if (effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Revived })
                {
                    lock (state.SyncRoot)
                    {
                        state.PreBakalAutoReviveUsed++;
                    }
                    byte[] n32 = LocalRevivalPackets.State(member.Character.Id, alive: true);
                    if (member.Context.Session == senderContext.Session)
                        await SendNoticeFrameAsync(senderContext, 32, sequence, n32, token);
                    else if (member.Context.TrySendBatch is { } enqueue)
                        enqueue([EncodeNoticeFrame(32, 0, n32)], () => memberSession.Snapshot.Active);
                    BroadcastLifeStateToPartyPeers(scope, member.Context, n32);
                }
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    /// <summary>
    /// 严格按 DNF.exe 0xe163b0 / 0xe16c2f / 0xe1a320 铁律将开战单人/全队安全送回等待区 (161, 2)：
    /// 先在副本内补发 N2292（写入 PreBakalMgr+0x3e8，避免 0x229 打开后被 0xe16942 跳过），
    /// 再发 N2290(state=5, subState=1/2) + N2291，最后执行 LocalDungeonReturnCommand + 下发 Area/Town(161, 2)。
    /// </summary>
    private static async ValueTask ReturnPartyToPreBakalWaitingAreaAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token,
        uint targetState,
        uint targetSubState,
        bool includeCounts = false)
    {
        var state = scope.AuthoritativeState;
        byte[]? cached2292;
        lock (state.SyncRoot)
        {
            state.PreBakalState = targetState;
            state.PreBakalSubState = targetSubState;
            cached2292 = targetSubState == PreBakalSubStateVictory ? state.LastPreBakalRewardNotice : null;
        }

        var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
        uint preBakalId = runtime.Catalog.PreBakal.DungeonId;

        foreach (var member in scope.OnlineMembers)
        {
            var memberContext = member.Context;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            bool isSender = memberSession == senderContext.Session;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            bool inPreBakalRun = memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                && dgnId == preBakalId;

            LocalCharacter? returnedChar = null;
            if (inPreBakalRun)
            {
                try
                {
                    if (memberRun!.Phase == LocalDungeonPhase.Loading)
                        await memberSession.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    var returnEffect = await memberSession.SubmitAsync(new LocalDungeonReturnCommand(), token);
                    if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } ch })
                        returnedChar = ch;
                }
                catch (NotSupportedException) { }
                catch (InvalidDataException) { }
            }

            if (isSender)
            {
                if (cached2292 is not null)
                    await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, sequence, cached2292, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
                if (includeCounts)
                    await SendPreBakalCountNoticesAsync(senderContext, sequence, member.OwnState, runtime, token);
                if (returnedChar is not null)
                {
                    var waitingActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    await SendNoticeFrameAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(waitingActor), token);
                    await SendNoticeFrameAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(waitingActor), token);
                }
                continue;
            }

            if (memberContext.TrySendBatch is not null)
            {
                var frames = new List<byte[]>(8);
                if (cached2292 is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, cached2292));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291));
                if (includeCounts)
                {
                    var (n537, n1434) = BuildPreBakalCountFrames(member.OwnState, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode, 0, n537));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode, 0, n1434));
                }
                if (returnedChar is not null)
                {
                    var waitingActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    frames.Add(EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(waitingActor)));
                    frames.Add(EncodeNoticeFrame(LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(waitingActor)));
                }
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask<bool> TryHandlePreBakalTimeoutAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token)
    {
        var state = scope.AuthoritativeState;
        bool timedOut;
        lock (state.SyncRoot)
        {
            timedOut = IsPreBakalTimedOutLocked(state, runtime);
        }
        if (!timedOut)
            return false;

        await ReturnPartyToPreBakalWaitingAreaAsync(
            scope,
            senderContext,
            sequence,
            runtime,
            token,
            targetState: PreBakalStateReward,
            targetSubState: PreBakalSubStateFailure,
            includeCounts: true);
        await senderContext.RecordResultAsync("Client110PreBakalTimeoutFailed", $"members={scope.OnlineMembers.Count}");
        return true;
    }

    private static byte[] BuildLegionTimerNotice(CharacterContentState state, uint legionType, RuntimeState runtime, bool initialize = true)
    {
        DateTimeOffset startedUtc;
        lock (state.SyncRoot)
        {
            if (legionType == (uint)Client110LegionType.Ispins)
                {
                startedUtc = state.IspinsStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.IspinsStartedAtUtc = startedUtc;
            }
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
                {
                startedUtc = state.CloisterStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.CloisterStartedAtUtc = startedUtc;
            }
            else if (legionType == (uint)Client110LegionType.DuskyIsland)
                {
                startedUtc = state.DuskyStartedAtUtc ?? runtime.Clock();
                if (initialize)
                    state.DuskyStartedAtUtc = startedUtc;
            }
            else
                startedUtc = runtime.Clock();
        }
        uint startUnix = checked((uint)Math.Max(0L, startedUtc.ToUnixTimeSeconds()));
        return Client110LegionPreBakalPackets.Notice1474(Client110LegionPreBakalPackets.DefaultLegionTimerDurationSeconds, startUnix);
    }

    private sealed class ManagedDungeonEntry(RouteContext context, ushort sequence)
    {
        public RouteContext Context { get; } = context;
        public ushort Sequence { get; } = sequence;
        public List<byte[]> Frames { get; } = [];
        public LocalDungeonState? Selected { get; set; }
        public LocalDungeonOutcome? Entered { get; set; }
        public bool PublicationAttempted { get; set; }

        public bool IsCurrentRun() => Context.Session.Snapshot.Active
            && Context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == Entered!.Run.RunId;
    }

    private static bool IsManagedEntryRosterCurrent(RuntimeState runtime, LegionPartyScope scope, RouteContext leader)
    {
        if (scope.OnlineMembers.Any(member =>
            !TryGetCharacter(member.Context, out var account, out var character)
            || account.OwnerGuid != member.Account.OwnerGuid
            || account.Epoch != member.Account.Epoch
            || character.Id != member.Character.Id))
            return false;

        var identity = LocalPartyModule.CaptureScope(leader.Session, leader.ChannelId, ready: false);
        var current = identity is null ? null : runtime.Parties?.For(identity);
        return scope.Roster is null
            ? current is null
            : current is not null
                && current.Generation == scope.Roster.Generation
                && current.Version == scope.Roster.Version
                && current.Leader == leader.Session.Id
                && current.Members.Length == scope.OnlineMembers.Count
                && current.Members.All(member => member.Identity.IsCurrent(ready: false));
    }

    private static async ValueTask<string?> TryEnterManagedDungeonForPartyAsync(
        RuntimeState runtime,
        LegionPartyScope scope,
        RouteContext leaderContext,
        ushort sequence,
        uint targetDungeon,
        Func<bool> attemptIsCurrent,
        Func<ManagedDungeonEntry, ValueTask<bool>> publishLeader,
        CancellationToken token,
        byte[]? legionTimerN1474 = null,
        Action<ManagedDungeonEntry>? prepareFrames = null,
        ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit)
    {
        if (!IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
            return "Party roster changed or a member is offline";

        var entries = new List<ManagedDungeonEntry>(scope.OnlineMembers.Count) { new(leaderContext, sequence) };
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session != leaderContext.Session)
            {
                if (member.Context.TrySendBatch is null)
                    return "Party member has no entry delivery channel";
                entries.Add(new(member.Context, 0));
            }
        }

        if (entries.Any(entry => entry.Context.Session.Snapshot.Get<LocalDungeonState>() is
            { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }))
            return "A party member already has an active dungeon";

        LocalDungeonPlanningIdentity? sharedIdentity = null;
        bool published = false;
        try
        {
            foreach (var entry in entries)
            {
                if (!attemptIsCurrent() || !IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
                    return "Party roster or raid attempt changed during admission";

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };

                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                    capture, entry.Sequence, quests: null, token, triggerLabel: "Legion managed entry");

                // Town recovery is already committed and must be projected even when the new entry is rejected.
                if (entry.Frames.Count > 0)
                {
                    if (entry.Context.Session == leaderContext.Session)
                    {
                        foreach (var frame in entry.Frames)
                            await entry.Context.SendAsync(frame, token);
                    }
                    else if (!entry.Context.TrySendBatchChunked(entry.Frames, () => entry.Context.Session.Snapshot.Active))
                    {
                        return "Party member town recovery frames could not be queued";
                    }
                    entry.Frames.Clear();
                }

                token.ThrowIfCancellationRequested();
                var beforeSelect = entry.Context.Session.Snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
                if (beforeSelect.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                    return "A party member entered another dungeon during admission";

                // Once queued, observe the session owner's commit result before
                // reacting to route cancellation. A canceled wait can outlive a COMMIT.
                var select = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(targetDungeon)
                    {
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = beforeSelect
                    },
                    CancellationToken.None);
                if (select.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged } selection)
                    return $"Character {entry.Context.Session.Id} selection rejected: {select.Outcome?.Status}";

                if (selection.Result == LocalDungeonStatus.SelectorOpened)
                    entry.Selected = selection.Run;
                token.ThrowIfCancellationRequested();

                var admit = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0)
                    {
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = selection.Run,
                        SharedIdentity = sharedIdentity,
                        ActorFirstAlignModulus = scope.IsMultiMemberParty ? 8 : 1,
                        ActorFirstAlignRemainder = scope.IsMultiMemberParty ? (int)(scope.LeaderSlot % 8) : 0
                    },
                    CancellationToken.None);

                if (admit.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } entered)
                    return $"Character {entry.Context.Session.Id} entry rejected: {(admit.Outcome as LocalDungeonOutcome)?.Reason ?? admit.Outcome?.Status}";

                entry.Entered = entered;
                token.ThrowIfCancellationRequested();
                var run = entered.Run;
                if (run.RunId == Guid.Empty || run.Definition?.Id != targetDungeon
                    || (sharedIdentity is { } expected && run.RunId != expected.RunId)
                    || !entry.IsCurrentRun())
                    return "Committed dungeon does not match the prepared party run";
                sharedIdentity ??= new LocalDungeonPlanningIdentity(run.RunId, run.Seed, run.ActorFirst, run.StartedAtTimestamp);
            }

            if (!attemptIsCurrent() || !IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
                return "Party roster or raid attempt changed during admission";

            foreach (var entry in entries)
            {
                prepareFrames?.Invoke(entry);

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                    {
                        if (member.Context.Session == entry.Context.Session)
                            continue;
                        var peerView = LocalEntryModule.View(member.Character);
                        entry.Frames.Add(EncodeNoticeFrame(2, entry.Sequence,
                            LocalActorProjection.Client110Mode0(capture, member.Context.Session.Snapshot, peerView)));
                        entry.Frames.Add(EncodeNoticeFrame(2, entry.Sequence,
                            LocalActorProjection.Client110PeerMode1(capture, member.Context.Session.Snapshot, member.Context.Session.Id, peerView)));
                    }

                    foreach (var member in scope.OnlineMembers)
                        entry.Frames.Add(EncodeNoticeFrame(3, entry.Sequence, LocalDungeonPackets.State(member.Character.Id)));
                }
                if (scope.Roster is not null)
                    entry.Frames.Add(EncodeNoticeFrame(26, entry.Sequence, LocalPartyP2pPackets.Host(scope.LeaderSlot)));

                entry.Frames.Add(EncodeNoticeFrame(27, entry.Sequence, Client110DungeonPackets.EmptyN27()));
                await Client110DungeonModule.SendEntryCoreAsync(
                    entry.Entered!, capture, entry.Sequence, acknowledgeEntry: false, token, consumableLimit: consumableLimit);
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                        entry.Frames.Add(EncodeNoticeFrame(3, entry.Sequence, LocalDungeonPackets.State(member.Character.Id)));
                }
                if (legionTimerN1474 is not null)
                    entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionTimerNoticeOpcode, entry.Sequence, legionTimerN1474));
            }

            token.ThrowIfCancellationRequested();
            bool CanPublish() => !token.IsCancellationRequested && attemptIsCurrent() && IsManagedEntryRosterCurrent(runtime, scope, leaderContext);
            foreach (var entry in entries.Skip(1))
            {
                entry.PublicationAttempted = true;
                if (!CanPublish() || !entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun))
                    return "Party member entry frames could not be queued";
            }

            if (!CanPublish())
                return "Party roster or raid attempt changed before entry delivery";

            entries[0].PublicationAttempted = true;
            if (!await publishLeader(entries[0]))
                return "Leader entry frames could not be queued";

            if (entries[0].Entered?.Run is { Definition.IndividualMapMovement: true, Room: { } startRoom } enteredRun)
            {
                lock (scope.AuthoritativeState.SyncRoot)
                {
                    scope.AuthoritativeState.ResetCreatedRoomsForRun(
                        enteredRun.RunId,
                        (startRoom.X, startRoom.Y),
                        entries.Select(e => e.Context.Session.Id));
                }
            }

            published = true;
            return null;
        }
        catch (Exception ex) when ((ex is NotSupportedException or InvalidDataException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
            && entries.All(entry => entry.Context.Session.UncertainCommit is null))
        {
            return ex.Message;
        }
        finally
        {
            if (!published)
            {
                foreach (var entry in entries)
                    await RollBackManagedDungeonEntryAsync(entry);
            }
        }
    }

    private static async ValueTask<bool> PublishManagedEntryAsync(ManagedDungeonEntry entry, CancellationToken token, bool batch = true)
    {
        if (batch && entry.Context.TrySendBatch is not null)
            return entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun);

        foreach (var frame in entry.Frames)
        {
            if (!entry.IsCurrentRun())
                return false;
            await entry.Context.SendAsync(frame, token);
        }

        return true;
    }

    private static async ValueTask RollBackManagedDungeonEntryAsync(ManagedDungeonEntry entry)
    {
        var context = entry.Context;
        if (!context.Session.Snapshot.Active || (entry.Selected is null && entry.Entered is null))
            return;

        try
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (entry.Entered is { } entered && run?.RunId == entered.Run.RunId
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            {
                if (run.Phase == LocalDungeonPhase.Loading)
                {
                    await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), CancellationToken.None);
                    run = context.Session.Snapshot.Get<LocalDungeonState>();
                    if (run?.RunId != entered.Run.RunId || run.Phase != LocalDungeonPhase.Ready)
                        return;
                }
            }
            else if (run is not { Phase: LocalDungeonPhase.Selecting } || !ReferenceEquals(run, entry.Selected))
            {
                return;
            }

            var effect = await context.Session.SubmitAsync(
                entry.Entered is null ? new LocalDungeonSelectionReturnCommand() : new LocalDungeonReturnCommand(),
                CancellationToken.None);
            if (effect.Outcome is not LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } returned })
            {
                await context.RecordResultAsync("Client110ManagedEntryRecoveryRejected", effect.Outcome?.Status ?? "Missing return outcome");
                return;
            }

            if (entry.PublicationAttempted)
            {
                var actor = LocalEntryModule.View(returned);
                if (context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobby })
                    actor = actor with { Town = checked((byte)lobby.Town), Area = checked((byte)lobby.Area), X = lobby.X, Y = lobby.Y, Direction = lobby.Direction, AreaState = 0 };
                var area = EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, entry.Sequence, Client110EntryPackets.Area(actor));
                var town = EncodeNoticeFrame(LocalEntryPackets.TownOpcode, entry.Sequence, Client110EntryPackets.Town(actor));
                if (context.TrySendBatch is not null)
                {
                    if (!context.TrySendBatchChunked([area, town], () => context.Session.Snapshot.Active))
                        await context.RecordResultAsync("Client110ManagedEntryRecoveryDeliveryFailed", "Town recovery frames could not be queued");
                }
                else
                {
                    await context.SendAsync(area, CancellationToken.None);
                    await context.SendAsync(town, CancellationToken.None);
                }
            }
        }
        catch (Exception ex)
        {
            await context.RecordResultAsync("Client110ManagedEntryRecoveryFailed", ex.ToString());
        }
    }

    private static async ValueTask EnterFollowerIntoManagedDungeonAsync(
        RouteContext peer,
        uint targetDungeon,
        byte hostSlot,
        LocalDungeonPlanningIdentity? sharedIdentity,
        CancellationToken token,
        LegionPartyScope? scope = null,
        byte[]? legionTimerN1474 = null)
    {
        if (!peer.Session.Snapshot.Active || peer.TrySendBatch is null)
            return;

        var existingRun = peer.Session.Snapshot.Get<LocalDungeonState>();
        if (existingRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
            return;

        var captured = new List<byte[]>();
        var captureCtx = Client110DungeonModule.WithBridgeFlag(peer) with
        {
            SendAsync = (frame, _) =>
            {
                captured.Add(frame);
                return ValueTask.CompletedTask;
            }
        };

        await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
            captureCtx, sequence: 0, quests: null, token, triggerLabel: "Legion FollowerEnter");

        LocalDungeonOutcome? peerOutcome = null;
        try
        {
            var selectEffect = await peer.Session.SubmitAsync(
                new LocalDungeonSelectCommand(targetDungeon) { DirectMoveReplaceActive = true },
                token);
            if (selectEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged })
            {
                var enterEffect = await peer.Session.SubmitAsync(
                    new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0)
                    {
                        DirectMoveReplaceActive = true,
                        SharedIdentity = sharedIdentity,
                        ActorFirstAlignModulus = scope is { IsMultiMemberParty: true } ? 8 : 1,
                        ActorFirstAlignRemainder = scope is { IsMultiMemberParty: true } ? (int)(hostSlot % 8) : 0
                    },
                    token);
                if (enterEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } committed)
                    peerOutcome = committed;
            }
        }
        catch (NotSupportedException)
        {
            return;
        }

        if (peerOutcome is null)
            return;

        if (scope is { OnlineMembers.Count: >= 2 })
        {
            foreach (var member in scope.OnlineMembers)
            {
                if (member.Context.Session == peer.Session)
                    continue;
                var otherView = LocalEntryModule.View(member.Character);
                captured.Add(EncodeNoticeFrame(2, 0, LocalActorProjection.Client110Mode0(captureCtx, member.Context.Session.Snapshot, otherView)));
                captured.Add(EncodeNoticeFrame(2, 0, LocalActorProjection.Client110PeerMode1(captureCtx, member.Context.Session.Snapshot, member.Context.Session.Id, otherView)));
            }
            foreach (var member in scope.OnlineMembers)
            {
                captured.Add(EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(member.Character.Id)));
            }
        }

        captured.Add(EncodeNoticeFrame(26, 0, LocalPartyP2pPackets.Host(hostSlot)));
        captured.Add(EncodeNoticeFrame(27, 0, Client110DungeonPackets.EmptyN27()));
        await Client110DungeonModule.SendEntryCoreAsync(
            peerOutcome, captureCtx, sequence: 0, acknowledgeEntry: false, token);

        if (scope is { OnlineMembers.Count: >= 2 })
        {
            foreach (var member in scope.OnlineMembers)
                captured.Add(EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(member.Character.Id)));
        }

        if (legionTimerN1474 is not null)
        {
            captured.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionTimerNoticeOpcode, 0, legionTimerN1474));
        }

        if (captured.Count > 0)
            peer.TrySendBatchChunked(captured, () => peer.Session.Snapshot.Active);
    }

    private static async ValueTask SyncPartyMemberLoadedN3Async(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        LocalCharacter senderCharacter,
        uint dungeonId,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0)
            return;

        byte[] selfStateFrame = EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(senderCharacter.Id));
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId }
                || peerDungeonId != dungeonId)
                continue;

            await SendNoticeFrameAsync(senderContext, 3, sequence, LocalDungeonPackets.State(member.Character.Id), token);
            if (peer.TrySendBatch is not null)
                peer.TrySendBatchChunked([selfStateFrame], () => peer.Session.Snapshot.Active);
        }
    }

    private static async ValueTask MirrorRoomMoveToPartyPeersAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        uint dungeonId,
        byte roomX,
        byte roomY,
        CancellationToken token,
        ReadOnlyMemory<byte> roomExtension = default,
        (byte X, byte Y)? clearedSourceRoom = null)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId, Room: { X: var px, Y: var py } }
                || peerDungeonId != dungeonId
                || (px == roomX && py == roomY))
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                {
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    peerRun = peer.Session.Snapshot.Get<LocalDungeonState>() ?? peerRun;
                }
                // 发起方所在旧房已清但队友服务端 ClearedRooms 滞后时先补齐清房状态，避免队友被 LocalDungeonNavigation.Destination 拒掉而裂房。
                if (clearedSourceRoom is { } clearedRoom
                    && peerRun.Room is { X: var curX, Y: var curY }
                    && curX == clearedRoom.X && curY == clearedRoom.Y
                    && !peerRun.ClearedRooms.Contains(clearedRoom))
                {
                    await peer.Session.SubmitAsync(new LocalDungeonSyncClearedRoomsCommand([clearedRoom], MarkDungeonCleared: false), token);
                    peerRun = peer.Session.Snapshot.Get<LocalDungeonState>() ?? peerRun;
                }
                var moveEffect = await peer.Session.SubmitAsync(
                    new LocalDungeonMoveCommand(roomX, roomY)
                    {
                        PartyFollower = peerRun.Death is not null,
                        ExtraRoomMonsters = senderContext.Client110RoomMonsters
                    },
                    token);
                if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.RoomStarted } movedOutcome
                    && peer.TrySendBatch is { } enqueue)
                {
                    var roomFrames = new List<byte[]>(4);
                    var capturePeer = Client110DungeonModule.WithBridgeFlag(peer) with
                    {
                        SendAsync = (frame, _) =>
                        {
                            var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                            if (!(decoded.Class == 1 && decoded.Opcode == 45))
                                roomFrames.Add(frame);
                            return ValueTask.CompletedTask;
                        }
                    };
                    byte? recipientSlot = member.Slot <= 3 ? member.Slot : null;
                    await Client110DungeonModule.SendRoomAsync(
                        movedOutcome,
                        capturePeer,
                        sequence: 0,
                        token,
                        recipientSlot: recipientSlot,
                        roomExtension: roomExtension);
                    if (roomFrames.Count > 0)
                        enqueue(roomFrames, () => peer.Session.Snapshot.Active);
                }
                else if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Rejected } rejectedOutcome)
                {
                    await peer.RecordResultAsync(
                        "Client110LegionPartyMoveMirrorRejected",
                        $"dgn={dungeonId}; from=({px},{py}); to=({roomX},{roomY}); reason={rejectedOutcome.Reason}");
                }
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException ex)
            {
                await peer.RecordResultAsync(
                    "Client110LegionPartyMoveMirrorFailed",
                    $"dgn={dungeonId}; from=({px},{py}); to=({roomX},{roomY}); err={ex.Message}");
            }
        }
    }

    private static async ValueTask<(RouteResult? Result, bool HandledIndividual, ReadOnlyMemory<byte> RoomExtension, (byte X, byte Y)? ClearedSourceRoom)> TryHandleManagedPartyMoveRoomAsync(
        LegionPartyScope scope,
        WirePacket packet,
        RouteContext context,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty)
            return default;

        var runBefore = context.Session.Snapshot.Get<LocalDungeonState>();
        if (runBefore is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition: { } definition })
            return default;

        Client110MoveRoomRequest move;
        try
        {
            move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
        }
        catch (ProtocolException)
        {
            return default;
        }

        ReadOnlyMemory<byte> moveRoomExtension = move.RoomExtension.Length == Client110DungeonPackets.RoomExtensionBytes
            ? move.RoomExtension.AsMemory()
            : default;

        byte? selfSlot = null;
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session == context.Session)
            {
                if (member.Slot <= 3)
                    selfSlot = member.Slot;
                break;
            }
        }
        if (selfSlot is not { } moverSlot)
            return default;

        (byte X, byte Y)? clearedSourceRoom = runBefore.Room is { } beforeRoom
            && (runBefore.ClearedRooms.Contains((beforeRoom.X, beforeRoom.Y))
                || !beforeRoom.Monsters.Any(m => m.BlocksRoom))
            ? (beforeRoom.X, beforeRoom.Y)
            : null;

        var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
        try
        {
            await Client110AvatarAutoPickup.SweepBeforeRoomMoveLockedAsync(ctx110, token);
            var effect = await context.Session.SubmitAsync(
                new LocalDungeonMoveCommand(move.X, move.Y)
                {
                    Layer = move.Layer,
                    Sequence = packet.Sequence,
                    ExtraRoomMonsters = context.Client110RoomMonsters
                },
                token);
            if (effect.Outcome is not LocalDungeonOutcome outcome)
                return default;

            switch (outcome.Result)
            {
                case LocalDungeonStatus.RoomStarted:
                    if (!definition.IndividualMapMovement)
                    {
                        await Client110DungeonModule.SendRoomAsync(
                            outcome,
                            ctx110,
                            packet.Sequence,
                            token,
                            recipientSlot: moverSlot,
                            roomExtension: moveRoomExtension);
                        return (new RouteResult("LocalDungeonRoomStarted"), false, moveRoomExtension, clearedSourceRoom);
                    }

                    // [individual map movement] 军团本（伊斯大陆四小龙 / 次元回廊）独立切房铁律：
                    // 对齐 DNF.exe 0x143fbf77f / 0x143fc0735..0x143fc0917 / 0x144a01740 / 0x143fb8502 及巴卡尔正殿实证：
                    // 1) 仅推进切房者本人房间态，绝不对队友提交 LocalDungeonMoveCommand 或下发队友自身槽位 N29；
                    // 2) 按每名成员各自的 CreatedRoomsBySession 判定 CreateRoom=1/0，防止 0x1446be050 重复建房覆盖崩溃；
                    // 3) 向同副本其余在线队友转发 N29(recipientSlot=moverSlot) + 5B N30，仅迁移过门者模型并立即清零切房锁 byte[0x14b4d0ec1]。
                    var state = scope.AuthoritativeState;
                    bool createForSelf;
                    lock (state.SyncRoot)
                    {
                        if (state.ActiveIndividualRunId != outcome.Run.RunId)
                        {
                            var initRoom = runBefore.Room is { } prevRoom ? ((byte X, byte Y)?)(prevRoom.X, prevRoom.Y) : null;
                            state.ResetCreatedRoomsForRun(
                                outcome.Run.RunId,
                                initRoom,
                                scope.OnlineMembers.Select(m => m.Context.Session.Id));
                        }
                        createForSelf = !state.IsRoomCreatedForSession(context.Session.Id, move.X, move.Y);
                        state.MarkRoomCreatedForSession(context.Session.Id, move.X, move.Y);
                    }

                    await Client110DungeonModule.SendRoomAsync(
                        outcome,
                        ctx110,
                        packet.Sequence,
                        token,
                        recipientSlot: moverSlot,
                        roomExtension: moveRoomExtension,
                        createRoomOverride: createForSelf);

                    byte[] createPeerN29 = EncodeNoticeFrame(29, 0,
                        Client110DungeonPackets.RoomStateSharedN29(
                            Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: true),
                            moverSlot,
                            moveRoomExtension.Span));
                    byte[] cachedPeerN29 = EncodeNoticeFrame(29, 0,
                        Client110DungeonPackets.RoomStateSharedN29(
                            Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: false),
                            moverSlot,
                            moveRoomExtension.Span));
                    byte[] unlockN30 = EncodeNoticeFrame(30, 0, new byte[5]);
                    byte[][] createBatch = [createPeerN29, unlockN30];
                    byte[][] cachedBatch = [cachedPeerN29, unlockN30];

                    int syncedPeers = 0;
                    foreach (var member in scope.OnlineMembers)
                    {
                        var peer = member.Context;
                        if (peer.Session == context.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                            continue;
                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                        if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                            || peerRun.RunId != outcome.Run.RunId)
                            continue;

                        bool createForPeer;
                        lock (state.SyncRoot)
                        {
                            if (state.ActiveIndividualRunId != outcome.Run.RunId)
                                continue;
                            createForPeer = !state.IsRoomCreatedForSession(peer.Session.Id, move.X, move.Y);
                            if (peer.TrySendBatch(createForPeer ? createBatch : cachedBatch, () =>
                                peer.Session.Snapshot.Active
                                && peer.Session.Snapshot.Get<LocalDungeonState>()?.RunId == outcome.Run.RunId))
                            {
                                state.MarkRoomCreatedForSession(peer.Session.Id, move.X, move.Y);
                                syncedPeers++;
                            }
                        }
                    }

                    await context.RecordResultAsync(
                        "Client110LegionIndividualMoveRoomSync",
                        $"dgn={definition.Id}; room=({move.X},{move.Y}); slot={moverSlot}; createSelf={createForSelf}; syncedPeers={syncedPeers}");
                    return (new RouteResult("LocalDungeonRoomStarted"), true, moveRoomExtension, clearedSourceRoom);

                case LocalDungeonStatus.RoomReplay:
                    await SendAckFrameAsync(ctx110, 45, packet.Sequence, [1], token);
                    return (new RouteResult("LocalDungeonRoomReplay"), definition.IndividualMapMovement, moveRoomExtension, clearedSourceRoom);

                case LocalDungeonStatus.Rejected:
                    await SendAckFrameAsync(ctx110, 45, packet.Sequence, [0, 4, 0], token);
                    return (new RouteResult("LocalDungeonRejected", outcome.Reason), definition.IndividualMapMovement, moveRoomExtension, clearedSourceRoom);

                default:
                    return default;
            }
        }
        catch (NotSupportedException)
        {
            return default;
        }
    }

    private static async ValueTask MirrorExitToPartyPeersAsync(
        LegionPartyScope scope,
        RouteContext leaderContext,
        uint exitedDungeonId,
        int channelType,
        RuntimeState runtime,
        CancellationToken token,
        bool preBakalClearedOrReward = false,
        byte[]? preBakalRewardNotice = null)
    {
        if (!scope.IsMultiMemberParty || !scope.IsSenderLeader || exitedDungeonId == 0)
            return;

        var state = scope.AuthoritativeState;
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == leaderContext.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId }
                || peerDungeonId != exitedDungeonId)
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                var returnEffect = await peer.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                if (returnEffect.Outcome is not LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } returnedChar })
                    continue;

                LocalCharacterView returnedActor;
                if (preBakalClearedOrReward && exitedDungeonId == runtime.Catalog.PreBakal.DungeonId)
                {
                    returnedActor = BuildPreBakalWaitingAreaActor(returnedChar);
                }
                else
                {
                    returnedActor = LocalEntryModule.View(returnedChar);
                    if (peer.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobbyPos })
                    {
                        returnedActor = returnedActor with
                        {
                            Town = checked((byte)lobbyPos.Town),
                            Area = checked((byte)lobbyPos.Area),
                            X = lobbyPos.X,
                            Y = lobbyPos.Y,
                            Direction = lobbyPos.Direction,
                            AreaState = 0
                        };
                    }
                }

                var frames = new List<byte[]>(8);
                if (preBakalClearedOrReward && preBakalRewardNotice is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, preBakalRewardNotice));
                frames.Add(EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(returnedActor)));
                frames.Add(EncodeNoticeFrame(LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(returnedActor)));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode, 0,
                    BuildNotice2262(member.OwnState, runtime.Catalog, runtime.StrictGates, state)));
                if (channelType == runtime.Catalog.Ispins.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, 0, BuildNotice2263(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, 0, BuildNotice2322(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, 0, BuildNotice2468(state, runtime.Catalog)));
                else if (channelType == runtime.Catalog.PreBakal.ChannelType)
                {
                    var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291));
                }

                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    private static void BroadcastLifeStateToPartyPeers(
        LegionPartyScope scope,
        RouteContext senderContext,
        byte[] n32Body)
    {
        if (!scope.IsMultiMemberParty)
            return;
        var senderRun = senderContext.Session.Snapshot.Get<LocalDungeonState>();
        Guid runId = senderRun?.RunId ?? Guid.Empty;
        if (runId == Guid.Empty)
            return;
        byte[] frame = EncodeNoticeFrame(32, 0, n32Body);
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready } && peerRun.RunId == runId)
                peer.TrySendBatch([frame], () => peer.Session.Snapshot.Active);
        }
    }

    private static async ValueTask MirrorMonsterDeathToPartyPeersAsync(
        LegionPartyScope scope,
        WirePacket packet,
        RouteContext senderContext,
        uint dungeonId,
        LocalDungeonState? afterRun,
        RouteResult innerResult,
        CancellationToken token)
    {
        if (!scope.IsMultiMemberParty || dungeonId == 0
            || innerResult.Outcome is not ("LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"))
            return;

        uint actorKey;
        ImmutableArray<byte> canonicalBody;
        try
        {
            var report = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
            if (report.ActorKey == 0)
                return;
            actorKey = report.ActorKey;
            if (!report.OpaqueTrailer.IsEmpty)
            {
                canonicalBody = report.CompleteBody;
            }
            else
            {
                byte[] extended = new byte[report.CompleteBody.Length + 4];
                report.CompleteBody.CopyTo(extended);
                canonicalBody = extended.ToImmutableArray();
            }
        }
        catch
        {
            return;
        }

        var currentRoom = afterRun?.Room;
        foreach (var member in scope.OnlineMembers)
        {
            var peer = member.Context;
            if (peer.Session == senderContext.Session || !peer.Session.Snapshot.Active)
                continue;
            var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (peerRun is not { Definition.Id: var peerDungeonId } || peerDungeonId != dungeonId)
                continue;
            if (peerRun.Phase == LocalDungeonPhase.Idle)
                continue;
            if (currentRoom is not null && peerRun.Room is { } peerRoom
                && (peerRoom.X != currentRoom.X || peerRoom.Y != currentRoom.Y))
                continue;
            if (actorKey <= ushort.MaxValue && peerRun.DeadActors.Contains((ushort)actorKey))
                continue;

            try
            {
                if (peerRun.Phase == LocalDungeonPhase.Loading)
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                // 活着的队友击杀 Boss 通关时，阵亡观战中的队友在服务端静默解除死亡锁，确保其合法拿到 DungeonCleared=true、N31 与后续 C117/C46/C72 结算。
                if (afterRun is { DungeonCleared: true } && peerRun.Death is not null)
                    await peer.Session.SubmitAsync(new LocalPhaseRevivalCommand(member.Character.Id), token);
                byte[] peerBody = canonicalBody.ToArray();
                if (peerBody.Length >= 6)
                    BinaryPrimitives.WriteUInt16LittleEndian(peerBody.AsSpan(4, 2), member.Character.Id);
                var effect = await peer.Session.SubmitAsync(
                    new LocalDungeonDeathCommand(actorKey, member.Character.Id, peerBody.ToImmutableArray()),
                    token);
                if (effect.Outcome is LocalDungeonCombatOutcome peerCombat
                    && peerCombat.Result is LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay
                    && peer.TrySendBatch is not null)
                {
                    var peerNotices = new List<byte[]>(2);
                    bool widePassive = peerCombat.Actor == 0 || LocalDungeonCombatRules.IsWidePassiveWire(peerCombat);
                    if (!widePassive && actorKey <= ushort.MaxValue)
                    {
                        // 对齐巴卡尔团本与 110CN 原生过门铁律：向同房队友同步下发 9B 空掉落 N38，
                        // 否则非击杀方（尤其是 Host 队长）缺少服务端死亡回执会判定房内仍有活怪而不开门/不发 C45。
                        peerNotices.Add(EncodeNoticeFrame(
                            38,
                            0,
                            Client110DungeonPackets.DropsN38((ushort)actorKey, [], member.Character.Id)));
                    }
                    if (peerCombat.DungeonClearCommitted
                        && !Client110DungeonModule.SuppressDungeonClearNoticeN31(peerCombat.Run.Definition?.Id))
                    {
                        peerNotices.Add(EncodeNoticeFrame(31, 0, Client110DungeonPackets.DungeonClearedNoticeN31()));
                    }
                    if (peerNotices.Count > 0)
                        peer.TrySendBatchChunked(peerNotices, () => peer.Session.Snapshot.Active);
                }
            }
            catch
            {
                // 单名队员镜像失败绝不中断主战斗流程
            }
        }
    }

    // -------------------------------------------------------------------------
    // Packet Builders From State
    // -------------------------------------------------------------------------

    private static byte[] BuildNotice2262(
        CharacterContentState state,
        Client110LegionBakalCatalog catalog,
        bool strictGates,
        CharacterContentState? progressState = null)
    {
        var progress = progressState ?? state;
        uint ispinsState;
        uint cloisterState;
        uint duskyState;
        short[] cloisterOrder;
        lock (progress.SyncRoot)
        {
            ispinsState = progress.IspinsState;
            cloisterState = progress.CloisterState;
            duskyState = progress.DuskyState;
            cloisterOrder = [.. progress.CloisterWeeklyBossOrder];
        }

        Client110LegionEntrySlot ispinsSlot;
        Client110LegionEntrySlot cloisterSlot;
        Client110LegionEntrySlot duskySlot;
        short[] ispinsOrder;
        short[] duskyOrder;

        lock (state.SyncRoot)
        {
            bool hideIspinsRewards = !strictGates && ispinsState is LegionContentStateIdle or LegionContentStateFinished;
            ispinsSlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.IspinsWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[0],
                Phase1RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[1],
                Phase2RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[2],
                Phase3RewardUsed: hideIspinsRewards ? (ushort)0 : state.IspinsPhaseRewardUsed[3]);

            bool hideCloisterRewards = !strictGates && cloisterState is LegionContentStateIdle or LegionContentStateFinished;
            cloisterSlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.CloisterWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[0],
                Phase1RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[1],
                Phase2RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[2],
                Phase3RewardUsed: hideCloisterRewards ? (ushort)0 : state.CloisterPhaseRewardUsed[3]);

            bool hideDuskyRewards = !strictGates && duskyState is LegionContentStateIdle or LegionContentStateFinished;
            duskySlot = new Client110LegionEntrySlot(
                WeeklyEntryUsed: strictGates ? state.DuskyWeeklyEntryUsed : (ushort)0,
                Phase0RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[0],
                Phase1RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[1],
                Phase2RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[2],
                Phase3RewardUsed: hideDuskyRewards ? (ushort)0 : state.DuskyPhaseRewardUsed[3]);

            ispinsOrder = [.. catalog.Ispins.DefaultWeeklyBossOrder];
            duskyOrder = [.. catalog.DuskyIsland.DefaultWeeklyBossOrder];
        }

        return Client110LegionPreBakalPackets.Notice2262(
            entrySlots: [ispinsSlot, cloisterSlot, duskySlot],
            weeklyBossOrder: [ispinsOrder, cloisterOrder, duskyOrder]);
    }

    private static byte[] BuildNotice2263(CharacterContentState state, Client110LegionBakalCatalog catalog)
    {
        lock (state.SyncRoot)
        {
            var dragons = new Client110LegionBossSlot[4];
            for (int i = 0; i < 4; i++)
                dragons[i] = new Client110LegionBossSlot(i, state.IspinsDragonStates[i]);

            var cards = new Client110IspinsOperCard[3];
            for (int i = 0; i < 3; i++)
            {
                var (operIdx, operParam) = state.IspinsOperCards[i];
                cards[i] = new Client110IspinsOperCard(
                    OperIndex: operIdx,
                    OperParam: operParam,
                    Field04: (ushort)(state.IspinsSelectedOper == i ? 1 : 0),
                    Field06: 0,
                    Pad07: 0);
            }

            return Client110LegionPreBakalPackets.Notice2263(
                usedRerollOrRetryCount: 0,
                activeOperSlot: (sbyte)Math.Clamp(state.IspinsSelectedOper, (short)-1, (short)2),
                contentState: state.IspinsState,
                subState: state.IspinsSubState,
                phaseIndex: state.IspinsPhaseIndex,
                field0F: state.IspinsState == LegionContentStateInProgress ? state.IspinsPhaseIndex : -1,
                dragonSlots: dragons,
                operationCards: cards,
                field4D: (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue));
        }
    }

    private static byte[] BuildNotice2322(CharacterContentState state, Client110LegionBakalCatalog catalog)
    {
        lock (state.SyncRoot)
        {
            // DNF.exe 0xe412f2 按 boss_slots[phase_index].BossId 索引当前关卡 Boss，前 3 槽须严格按本周轮换顺序写入。
            var bosses = new Client110LegionBossSlot[5];
            var placed = new bool[5];
            int cursor = 0;
            for (int i = 0; i < 3; i++)
            {
                short bossIdx = state.CloisterWeeklyBossOrder[i];
                if (bossIdx is >= 0 and < 5 && !placed[bossIdx])
                {
                    bosses[cursor++] = new Client110LegionBossSlot(bossIdx, state.CloisterBossStates[bossIdx]);
                    placed[bossIdx] = true;
                }
            }
            for (int i = 0; i < 5 && cursor < 5; i++)
            {
                if (!placed[i])
                    bosses[cursor++] = new Client110LegionBossSlot(i, state.CloisterBossStates[i]);
            }

            var opers = new Client110CloisterOperSlot[4];
            for (int i = 0; i < 4; i++)
            {
                var tier = catalog.DimensionCloister.OperationTiers[i];
                var (operIdx, operParam) = state.CloisterOperCards[i];
                // DNF.exe 0x140e3e66e..0x140e3e6f2 + 真实 myresdimensioncloister.etc 实证：
                // - card.type == 3/8（速战速决 8 [type=3] / 超越之战 9 [type=8]）从 [slot+0x02] (OperParam) 读取数值；
                // - 其余卡片（明晰知觉 1 / 记忆激活 3 / 记忆扭曲 4 / 暗黑扩张 5 / 健忘症 6 [type=6] / 无精打采 7）从 [slot+0x04] (Field04) 读取数值，[slot+0x02] 为属性/目标索引(0)。
                bool usesSlot02 = operIdx is 8 or 9;
                opers[i] = new Client110CloisterOperSlot(
                    OperIndex: operIdx,
                    OperParam: usesSlot02 ? operParam : (short)0,
                    Field04: usesSlot02 ? (ushort)0 : unchecked((ushort)operParam),
                    Field06: 0,
                    Field07: 0,
                    TranscendenceOrState: tier.IsTranscendence ? (byte)1 : (byte)0,
                    Pad09: 0);
            }

            return Client110LegionPreBakalPackets.Notice2322(
                usedRetryOrRerollCount: state.CloisterUsedRetry,
                activeOperSlot: (sbyte)Math.Clamp(state.CloisterSelectedOper, (short)-1, (short)3),
                contentState: state.CloisterState,
                subState: state.CloisterSubState,
                phaseIndex: state.CloisterPhaseIndex,
                field0F: state.CloisterState == LegionContentStateInProgress ? state.CloisterPhaseIndex : -1,
                field13: -1,
                bossSlots: bosses,
                operationDifficultySlots: opers,
                field69: state.CloisterUsedReroll);
        }
    }

    private static byte[] BuildNotice2468(
        CharacterContentState state,
        Client110LegionBakalCatalog catalog,
        int? projectedPhase = null,
        (short OperIndex, short OperParam)? projectedPhaseCard = null,
        bool entering = false)
    {
        lock (state.SyncRoot)
        {
            int effectivePhase = Math.Clamp(projectedPhase ?? state.DuskyPhaseIndex, 0, 2);
            uint effectiveState = entering ? LegionContentStateInProgress : state.DuskyState;

            var bosses = new Client110LegionBossSlot[3];
            for (int i = 0; i < 3; i++)
            {
                int bossState = entering && i == effectivePhase && state.DuskyBossStates[i] < 2
                    ? 1
                    : state.DuskyBossStates[i];
                bosses[i] = new Client110LegionBossSlot(i, bossState);
            }

            // DNF.exe 0xACF920 (ApplyInfo_N2468) + 0xACD620 (ApplyDungeonVars) + 0xACFEE7 实证：
            // 1) +0x2f..+0x4c stageSlots[3] 遍历非零 OperIndex 推入 m_activeOpers，进图/切房写 c:operation_1..k，
            //    并取 m_activeOpers.back()->IsUnshackled() (0xAD67A0) 写入 c:is_unshackled（三图拉尔戈靠此变量进因果浓缩态并变身因果毁灭之拉尔戈）；
            //    因此仅 i <= effectivePhase 的已通关/当前已选阶段可填真实卡片 ID，待选或未来未达阶段必须填 Empty(OperIndex=0)。
            // 2) ST_OPER_SLOT (10B): +0x00 u16 OperIndex, +0x02 u8 IsLocked(0), +0x04 i16 OperParam ([card+0x110]), +0x08 u8 IsLiberation。
            var stageSlots = new Client110CloisterOperSlot[3];
            for (int i = 0; i < 3; i++)
            {
                (short stageCardId, short stageParam) = i > effectivePhase
                    ? default
                    : (i == effectivePhase && projectedPhaseCard is { OperIndex: > 0 } projected
                        ? projected
                        : state.DuskyStageSelectedCards[i]);
                bool isLibStage = stageCardId is >= 15 and <= 17;
                stageSlots[i] = stageCardId > 0
                    ? new Client110CloisterOperSlot(
                        OperIndex: stageCardId,
                        OperParam: 0,
                        Field04: unchecked((ushort)stageParam),
                        Field06: 0,
                        Field07: 0,
                        TranscendenceOrState: isLibStage ? (byte)1 : (byte)0,
                        Pad09: 0)
                    : new Client110CloisterOperSlot(OperIndex: 0, OperParam: 0, Field04: 0);
            }

            var opers = new Client110CloisterOperSlot[4];
            for (int i = 0; i < 4; i++)
            {
                var tier = catalog.DuskyIsland.OperationTiers[i];
                var (operIdx, operParam) = state.DuskyOperCards[i];
                opers[i] = new Client110CloisterOperSlot(
                    OperIndex: operIdx,
                    OperParam: 0,
                    Field04: unchecked((ushort)operParam),
                    Field06: 0,
                    Field07: 0,
                    TranscendenceOrState: tier.IsLiberation ? (byte)1 : (byte)0,
                    Pad09: 0);
            }

            return Client110LegionPreBakalPackets.Notice2468(
                selectedOperOrRetry: state.DuskyUsedRetry,
                activeOperSlot: (sbyte)Math.Clamp(state.DuskySelectedOper, (short)-1, (short)3),
                contentState: effectiveState,
                subState: state.DuskySubState,
                phaseIndex: effectivePhase,
                field0F: effectiveState == LegionContentStateInProgress ? effectivePhase : -1,
                field13: -1,
                bossSlots: bosses,
                stageSlots: stageSlots,
                operationDifficultySlots: opers,
                field77: state.DuskyUsedReroll);
        }
    }

    private static (byte[] Info2290, byte[] Gauge2291) BuildPreBakalNotices(CharacterContentState state, RuntimeState runtime, bool entering = false)
    {
        lock (state.SyncRoot)
        {
            uint projectedState = entering ? PreBakalStateInProgress : state.PreBakalState;
            uint remainSec = runtime.Catalog.PreBakal.TimeLimitSeconds;
            if (projectedState == PreBakalStateStarting)
            {
                remainSec = state.PreBakalCountdownSeconds > 0 ? state.PreBakalCountdownSeconds : 6u;
            }
            else if (projectedState == PreBakalStateInProgress && state.PreBakalStartedAtUtc is { } started)
            {
                long elapsed = Math.Max(0, (long)(runtime.Clock() - started).TotalSeconds);
                remainSec = elapsed >= remainSec ? 0u : checked((uint)(remainSec - elapsed));
            }

            var dragons = new Client110PreBakalDragonState[3];
            for (int i = 0; i < 3; i++)
            {
                var def = runtime.Catalog.PreBakal.ThreeDragons[i];
                dragons[i] = new Client110PreBakalDragonState(
                    DragonId: def.DragonId,
                    DragonState: state.PreBakalDragonStates[i],
                    CurrentValue: state.PreBakalDragonHp[i],
                    MaxValue: def.MaxGauge);
            }

            byte[] info = Client110LegionPreBakalPackets.Notice2290(
                state: projectedState,
                subStateOrFlag: state.PreBakalSubState,
                remainTimeSec: remainSec,
                moraleOrBuffGauge: state.PreBakalMoraleGauge,
                mazeGrid49: state.PreBakalMaze,
                threeDragons: dragons,
                // DNF.exe 0xe19a30: 剩余复活币 = [+0x498] (fieldF3) - [+0x494] (fieldF2)
                fieldF2: (byte)Math.Clamp(state.PreBakalReviveCoinsUsed, 0, byte.MaxValue),
                fieldF3: (byte)Math.Clamp(state.PreBakalReviveCoins, 1, byte.MaxValue),
                fieldF4: (uint)state.CountPreBakalDragonsKilled(),
                reenterCooldownEndTime: state.PreBakalReenterCooldownEndUnix,
                dragonExtraFlags3: state.PreBakalDragonExtraFlags,
                fieldFF: 0);

            byte[] gauge = Client110LegionPreBakalPackets.Notice2291(
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[0]),
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[1]),
                Math.Min(PreBakalMaxLocalGauge, state.PreBakalLocalGauges[2]));

            return (info, gauge);
        }
    }

    // -------------------------------------------------------------------------
    // Safe Reward Delivery (Optional Delegate or Transactional Town System Mail)
    // -------------------------------------------------------------------------

    private static async ValueTask FlushPendingRewardsIfReadyAsync(
        RouteContext context,
        ushort sequence,
        CharacterContentState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        List<Client110LegionRewardGrant>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingRewards.Count == 0)
                return;

            // 若走外部回调，直接取走；若走内置系统邮件，需确保当前处于 TownReady 且不在副本内以免触犯事务场景约束。
            bool canDeliverMail = runtime.RewardGranter is not null || IsTownReadyForMail(context);
            if (!canDeliverMail)
                return;

            batch = new List<Client110LegionRewardGrant>(state.PendingRewards.Count);
            while (state.PendingRewards.Count > 0)
                batch.Add(state.PendingRewards.Dequeue());
        }

        for (int i = 0; i < batch.Count; i++)
        {
            var grant = batch[i];
            bool delivered = false;

            if (runtime.RewardGranter is { } granter)
            {
                delivered = await granter(context, grant, token);
            }
            else if (runtime.ItemTemplates is { } templates)
            {
                delivered = await TryDeliverSystemMailAsync(
                    context,
                    sequence,
                    grant,
                    templates,
                    runtime.PrepareItems,
                    runtime.PrepareLock,
                    runtime.Clock(),
                    token,
                    runtime.Catalog.EquipmentRewards);
            }
            else
            {
                // 未提供发放器与模板库时，记录审计事件但不破坏状态或数据库事务。
                delivered = true;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingRewards.Enqueue(grant);
            }

            await context.RecordResultAsync("Client110LegionRewardDelivery", JsonSerializer.Serialize(new
            {
                grant.DeliveryKey,
                grant.ContentCode,
                Delivered = delivered,
                ItemCount = grant.Items.Length
            }));
        }
    }

    private static bool IsTownReadyForMail(RouteContext context)
    {
        var snap = context.Session.Snapshot;
        var account = snap.Get<LocalAccountSnapshot>();
        if (account is not { Selected.Gameplay.Initialized: true }
            || !LocalEntryRules.Owns(account, context.Session.Id))
            return false;

        bool readyTown = account.Phase == LocalEntryPhase.TownReady;
        bool readySpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, snap.Get<LocalChannelState>())
            && snap.Get<LocalChannelState>() is { PendingPlacement: false };
        if (!readyTown && !readySpecialLobby)
            return false;

        if (snap.Get<LocalTownRecovery>()?.Current(account) == true)
            return false;

        var dungeon = snap.Get<LocalDungeonState>();
        return dungeon is null || dungeon.Phase == LocalDungeonPhase.Idle;
    }

    private static async ValueTask<bool> TryDeliverSystemMailAsync(
        RouteContext context,
        ushort sequence,
        Client110LegionRewardGrant grant,
        ILocalItemTemplates templates,
        Action<IEnumerable<uint>>? prepareItems,
        object prepareLock,
        DateTimeOffset now,
        CancellationToken token,
        Client110LegionEquipmentRewardPool? equipmentPool = null)
    {
        var requestedIds = new List<uint>(grant.Items.Length);
        for (int i = 0; i < grant.Items.Length; i++)
        {
            var (itemId, count) = grant.Items[i];
            if (itemId != 0 && count != 0)
                requestedIds.Add(itemId);
        }

        if (requestedIds.Count == 0)
            return true;

        if (prepareItems is not null)
        {
            try
            {
                lock (prepareLock)
                    prepareItems(requestedIds.Distinct().ToArray());
            }
            catch (Exception ex)
            {
                await context.RecordResultAsync("Client110LegionRewardPrepareFailed", JsonSerializer.Serialize(new
                {
                    grant.DeliveryKey,
                    grant.ContentCode,
                    ItemIds = requestedIds,
                    Reason = ex.Message
                }));
                return false;
            }
        }

        var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var missingIds = new List<uint>();
        for (int i = 0; i < grant.Items.Length; i++)
        {
            var (itemId, count) = grant.Items[i];
            if (itemId == 0 || count == 0)
                continue;
            if (templates.Get(itemId) is not { } template)
            {
                missingIds.Add(itemId);
                continue;
            }
            uint equipmentQualitySeed = DeterministicQualitySeed(grant.DeliveryKey, i);
            bool isCustomEpic = equipmentPool is not null && equipmentPool.CustomEpics.Contains(itemId);
            var optionRule = ResolveContentOptionLevelRule(grant.ContentCode, grant.MailTitle, isCustomEpic);
            int itemIndex = i;
            ulong DeterministicOptionRoll(ulong bound)
                => bound <= 1 ? 0 : DeterministicDraw($"{grant.DeliveryKey}:opt:{itemIndex}", 0, (uint)Math.Min(bound, uint.MaxValue)) % bound;
            attachments.Add(BuildDirectRewardGrant(template, count, now, equipmentQualitySeed, optionRule, random: DeterministicOptionRoll));
        }

        if (attachments.Count == 0)
        {
            await context.RecordResultAsync("Client110LegionRewardTemplateMissing", JsonSerializer.Serialize(new
            {
                grant.DeliveryKey,
                grant.ContentCode,
                MissingItemIds = missingIds
            }));
            return false;
        }

        try
        {
            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var draft = new LocalSystemMailDraft(
                grant.MailSender,
                grant.MailTitle,
                grant.MailBody,
                Gold: 0,
                attachments.ToImmutable());
            uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
            var result = await context.Session.SubmitAsync(
                new LocalSystemMailCommand(grant.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                token);
            if (result.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
            {
                await ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            await context.RecordResultAsync("Client110LegionRewardDeliveryError", $"{grant.DeliveryKey}: {ex.Message}");
            return false;
        }
    }

    internal static LocalClient110OptionLevelRule? ResolveContentOptionLevelRule(
        string? contentCode,
        string? mailTitle = null,
        bool isCustomEpic = false)
        => contentCode switch
        {
            // 严格对齐 110CN PVF 原版翻牌 booster [action type] 词条等级规则：
            // 伊斯翻牌：普通/融合 10332481/10344972/10344973 -> gid=10 c0 (55~80, 均58.2)；3阶定制 10334099 -> gid=10 c1 (63~80, 均66.5)
            "ispins" => isCustomEpic
                ? new LocalClient110OptionLevelRule(10, 4, 1)
                : new LocalClient110OptionLevelRule(10, 4, 0),
            // 次元回廊翻牌：普通 10338477..10338493 -> gid=17 c0 (63~80, 均65.0)；定制 10338488/10338500 -> gid=17 c1 (68~80, 均70.5)
            "dimension_cloister" => isCustomEpic
                ? new LocalClient110OptionLevelRule(17, 4, 1)
                : new LocalClient110OptionLevelRule(17, 4, 0),
            // 幽暗岛翻牌：1~3阶 10351588..10351603 -> gid=29 c0 (72~75, 均73.5)；因果毁灭 10351610/10351611 -> gid=31 c0 (75~78, 均76.5)
            "dusky_island" => mailTitle is not null && mailTitle.Contains("因果毁灭", StringComparison.Ordinal)
                ? new LocalClient110OptionLevelRule(31, 4, 0)
                : new LocalClient110OptionLevelRule(29, 4, 0),
            // 机械崛起：开战 -> gid=10 c0 (55~80, 均58.2)
            "pre_bakal" => new LocalClient110OptionLevelRule(10, 4, 0),
            // 巴卡尔攻坚战（普通/困难个人翻牌 10337792..10337796 / 10342638..10342645）-> gid=14 c9 (70~80, 均72.5)
            "bakal_raid_flip" or "bakal_raid_auction" => new LocalClient110OptionLevelRule(14, 4, 9),
            "gaebolg" => new LocalClient110OptionLevelRule(26, 4, 1),       // 盖波加：58~73级
            "noblesse_code" => new LocalClient110OptionLevelRule(28, 4, 1), // 贵族机要：31~56级
            _ => null
        };

    internal static LocalAssetGrant BuildDirectRewardGrant(
        LocalItemTemplate template,
        uint count,
        DateTimeOffset now,
        uint? qualitySeed = null,
        LocalClient110OptionLevelRule? optionLevelRule = null,
        ILocalClient110GrowthCatalog? growth110 = null,
        Func<ulong, ulong>? random = null)
    {
        uint safeCount = Math.Min(count, Math.Max(1u, template.StackLimit));
        LocalAssetGrant grant;
        if (template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment && qualitySeed is > 0 and < 999_999_999)
        {
            grant = new LocalAssetGrant(template, 1u, new LocalItemAttributes(qualitySeed.Value, template.MaximumDurability));
        }
        else
        {
            try
            {
                grant = LocalGiftBoxRules.Grant(template, safeCount, now);
            }
            catch (InvalidDataException)
            {
                uint quality = template.Kind == LocalItemKind.Stackable ? 0u : (qualitySeed is > 0 and < 999_999_999 ? qualitySeed.Value : 500_000_000u);
                grant = new LocalAssetGrant(template, safeCount, new LocalItemAttributes(quality, template.MaximumDurability));
            }
        }

        if (optionLevelRule is { } rule
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && (growth110 ?? LocalAssetsModule.Client110GrowthCatalog) is { } growth)
        {
            bool isSeon110 = template.MinimumLevel >= 110;
            if (growth.RollOptionLevel(rule, isSeon110, random) is { } rolledLv
                && LocalClient110GrowthRules.BuildSeededOptions(template, growth, rolledLv) is { } seeded)
            {
                grant = grant with { Attributes = grant.Attributes with { Epic110Options = seeded } };
            }
        }

        return grant;
    }

    internal static uint DeterministicQualitySeed(string deliveryKey, int index)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{deliveryKey}:quality:{index}"), hash);
        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(hash);
        return (raw % 999_999_998u) + 1u;
    }

    internal static uint DeterministicDraw(string seedKey, int step, uint modulus)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{seedKey}:{step}"), hash);
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % modulus;
    }

    private const uint ItemBeryl = 10327283u;                 // 金绿柱石
    private const uint ItemFlawlessCore = 10327281u;          // 炉岩核
    private const uint ItemWarpedCube = 10336286u;            // 扭曲的次元晶体
    private const uint ItemDimFloatingStone = 10343400u;      // 微光悬浮石
    private const uint ItemIspinsSplitBreath = 10334652u;     // 分裂的四方龙息
    private const uint ItemIspinsFusedBreath = 10334653u;     // 融合的四方龙息
    private const uint ItemCloisterHazyFragment = 10338507u;  // 朦胧的记忆碎片
    private const uint ItemCloisterRadiantFragment = 10338508u; // 耀眼的记忆碎片
    private const uint ItemCloisterValorTrace = 10338517u;    // 勇者光迹 - 大魔法师的次元回廊
    private const uint ItemDuskySettledAura = 10350666u;      // 沉淀的幽紫妖气
    private const uint ItemDuskyFloatingAura = 10350667u;     // 飘浮的幽紫妖气
    private const uint ItemDuskyVictorMedal = 10350728u;      // 制胜者奖章 - 幽暗岛
    private const uint ItemBurningBakalSeal = 10336285u;      // 燃烧的爆龙王印章

    /// <summary>
    /// 按真实 110CN PVF 军团本翻牌结构（稀有装备/定制/贴膜概率 ×3）抽取单阶段翻牌装备与专属融合贴膜：
    /// - 伊斯大陆（stolenlandispins.etc）：1/2阶 0 史诗 + 3.75%(1.25%×3)贴膜；3阶 60%(20%×3)定制史诗 + 3.75%贴膜；全通无保底贴膜；
    /// - 次元回廊（myresdimensioncloister.etc）：1/2阶 0 史诗 + 5%(1.67%×3)贴膜；3/超越阶 60%(20%×3)定制史诗 + 5%贴膜；全通无保底贴膜；
    /// - 幽暗岛（duskyisland.etc）：1阶 必1史诗/0贴膜；2阶 必1史诗 + 60%定制 + 3%(1%×3)贴膜；3阶 必1史诗 + 100%定制 + 15%(5%×3)贴膜；因果毁灭 必2史诗(含定制) + 必1贴膜。
    /// </summary>
    internal static (ImmutableArray<uint> BasicEquips, ImmutableArray<uint> AdditionalEquips) RollLegionStageEquipments(
        Client110LegionEquipmentRewardPool pool,
        ImmutableArray<uint> fusionPool,
        string seedKey,
        int guaranteedEpics,
        int bonusCustomChancePer10000,
        int fusionChancePer10000,
        int customSharePer10000 = 3_000,
        bool forceFirstCustomEpic = false,
        bool includeGuaranteedFusion = false)
    {
        var basic = ImmutableArray.CreateBuilder<uint>(4);
        var additional = ImmutableArray.CreateBuilder<uint>(2);
        int step = 0;

        uint PickEpic(bool forceCustom)
        {
            bool useCustom = !pool.CustomEpics.IsDefaultOrEmpty
                && (forceCustom || pool.FixedEpics.IsDefaultOrEmpty || DeterministicDraw(seedKey, step++, 10_000u) < (uint)customSharePer10000);
            var source = useCustom ? pool.CustomEpics : pool.FixedEpics;
            if (source.IsDefaultOrEmpty)
                return 0u;
            return source[(int)DeterministicDraw(seedKey, step++, (uint)source.Length)];
        }

        uint PickFusion()
        {
            if (fusionPool.IsDefaultOrEmpty)
                return 0u;
            return fusionPool[(int)DeterministicDraw(seedKey, step++, (uint)fusionPool.Length)];
        }

        for (int i = 0; i < guaranteedEpics; i++)
        {
            uint epic = PickEpic(i == 0 && forceFirstCustomEpic);
            if (epic != 0)
                basic.Add(epic);
        }

        if (bonusCustomChancePer10000 >= 10_000
            || (bonusCustomChancePer10000 > 0 && DeterministicDraw(seedKey, step++, 10_000u) < (uint)bonusCustomChancePer10000))
        {
            uint bonusCustom = PickEpic(forceCustom: true);
            if (bonusCustom != 0)
                basic.Add(bonusCustom);
        }

        if (!includeGuaranteedFusion
            && !fusionPool.IsDefaultOrEmpty
            && (fusionChancePer10000 >= 10_000
                || (fusionChancePer10000 > 0 && DeterministicDraw(seedKey, step++, 10_000u) < (uint)fusionChancePer10000)))
        {
            uint bonusFusion = PickFusion();
            if (bonusFusion != 0)
                basic.Add(bonusFusion);
        }

        if (includeGuaranteedFusion)
        {
            uint guaranteedFusion = PickFusion();
            if (guaranteedFusion != 0)
                additional.Add(guaranteedFusion);
        }

        return (basic.ToImmutable(), additional.ToImmutable());
    }

    /// <summary>
    /// 按原版概率 ×3 抽取机械崛起：开战通关翻牌装备：
    /// 必给 1 件 105 史诗 + 50% 追加第 2 件（自定义占比 35%）+ 10% 概率追加 1 件巴卡尔防具融合贴膜。
    /// </summary>
    internal static ImmutableArray<uint> RollPreBakalEquipments(Client110LegionEquipmentRewardPool pool, string seedKey)
    {
        var items = ImmutableArray.CreateBuilder<uint>(3);
        int step = 0;

        uint PickEpic()
        {
            bool useCustom = !pool.CustomEpics.IsDefaultOrEmpty
                && (pool.FixedEpics.IsDefaultOrEmpty || DeterministicDraw(seedKey, step++, 10_000u) < 3_500u);
            var source = useCustom ? pool.CustomEpics : pool.FixedEpics;
            return source.IsDefaultOrEmpty ? 0u : source[(int)DeterministicDraw(seedKey, step++, (uint)source.Length)];
        }

        uint first = PickEpic();
        if (first != 0)
            items.Add(first);

        if (DeterministicDraw(seedKey, step++, 10_000u) < 5_000u)
        {
            uint second = PickEpic();
            if (second != 0)
                items.Add(second);
        }

        if (!pool.BakalFusions.IsDefaultOrEmpty && DeterministicDraw(seedKey, step++, 10_000u) < 1_000u)
            items.Add(pool.BakalFusions[(int)DeterministicDraw(seedKey, step++, (uint)pool.BakalFusions.Length)]);

        return items.ToImmutable();
    }

    internal static async ValueTask ProjectDirectRewardDeliveryAsync(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? priorAssets,
        LocalCommerceOutcome outcome,
        CancellationToken token)
    {
        if (outcome.Assets is { } assets && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, assets)))
        {
            var oldBag = priorAssets is null
                ? new Dictionary<ushort, LocalItemAsset>()
                : LocalItemRules.All(priorAssets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var newBag = LocalItemRules.All(assets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var changes = newBag.Values
                .Where(row => !oldBag.TryGetValue(row.Slot, out var old) || !LocalItemRules.Same(old, row))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            var cleared = oldBag.Keys.Except(newBag.Keys).ToArray();
            bool goldChanged = priorAssets is null || priorAssets.Gold != assets.Gold;
            if (changes.Length > 0 || cleared.Length > 0 || goldChanged)
            {
                uint? goldU32 = goldChanged
                    ? (assets.Gold <= 0 ? 0u : assets.Gold >= uint.MaxValue ? uint.MaxValue : (uint)assets.Gold)
                    : null;
                await SendNoticeFrameAsync(context, 14, sequence,
                    Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(goldU32, changes, cleared), token);
            }

            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, priorAssets, assets, token);
        }

        if (outcome.MailId != 0 && outcome.Account.Selected is not null)
            await Client110AssetsSkillsModule.ProjectMailbox110Async(context, sequence, outcome.Account, token);
    }

    // -------------------------------------------------------------------------
    // Initial Channel Sync Helper (Channels 81 / 83 / 84 / 91)
    // -------------------------------------------------------------------------

    private static async ValueTask SyncSpecialChannelAsync(
        RouteContext context,
        ushort sequence,
        int channelType,
        LegionPartyScope scope,
        CharacterContentState ownState,
        RuntimeState runtime,
        CancellationToken token)
    {
        var authState = scope.AuthoritativeState;
        if (!IsInManagedDungeon(context, runtime.Catalog, out _))
        {
            lock (authState.SyncRoot)
                authState.ResetFinishedLegionIfNeeded(channelType, runtime.Catalog);
        }

        // 1. 推送 N108 合并后的活动开关（保留常规活动、战令 2520 及其截止时间与全天候常驻团本/军团开关，避免互相覆盖）
        uint? battlePassEndsAt = Client110FestivalItemsModule.ResolveActiveBattlePassEndsAt(runtime.BattlePass, runtime.Clock());
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.EventInfoNoticeOpcode,
            sequence,
            Client110FestivalItemsPackets.EventVisibility108(runtime.OpenEventIds, battlePassEndsAt),
            token);

        // 2. 推送 N2262 (84B) 军团周入场与每周轮换 Boss 顺序
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
            sequence,
            BuildNotice2262(ownState, runtime.Catalog, runtime.StrictGates, authState),
            token);

        // 3. 按当前特殊频道推送专属状态面板
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode,
                sequence,
                BuildNotice2263(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode,
                sequence,
                BuildNotice2322(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            await SendNoticeFrameAsync(
                context,
                Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode,
                sequence,
                BuildNotice2468(authState, runtime.Catalog),
                token);
        }
        else if (channelType == runtime.Catalog.PreBakal.ChannelType)
        {
            await SendPreBakalCountNoticesAsync(context, sequence, ownState, runtime, token);
            var (info2290, gauge2291) = BuildPreBakalNotices(authState, runtime);
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
        }

        await context.RecordResultAsync("Client110SpecialChannelSynced", $"channel={channelType}");
    }

    private static (byte[] Notice537, byte[] Notice1434) BuildPreBakalCountFrames(
        CharacterContentState state,
        RuntimeState runtime)
    {
        byte remainingEntries;
        uint rewardUsed;
        lock (state.SyncRoot)
        {
            int limit = Math.Clamp((int)runtime.Catalog.PreBakal.WeeklyEntryLimit, 1, byte.MaxValue);
            int used = runtime.StrictGates ? state.PreBakalWeeklyEntryUsed : 0;
            remainingEntries = (byte)Math.Clamp(limit - used, 0, byte.MaxValue);
            rewardUsed = runtime.StrictGates && state.PreBakalWeeklyRewardClaimed ? 1u : 0u;
        }

        byte[] n537 = LocalEvildomWarPackets.Counters(runtime.Catalog.PreBakal.DungeonId, remainingEntries, remainingEntries);
        byte[] n1434 = Client110LegionPreBakalPackets.Notice1434SingleRaid(
            raidType: Client110BakalRaidPackets.RaidType,
            dailyClearCount: rewardUsed,
            weeklyClearCount: rewardUsed,
            subType: 0,
            subKind0Used: rewardUsed,
            subKind1Used: rewardUsed);
        return (n537, n1434);
    }

    private static async ValueTask SendPreBakalCountNoticesAsync(
        RouteContext context,
        ushort sequence,
        CharacterContentState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        var (n537, n1434) = BuildPreBakalCountFrames(state, runtime);

        // N537 (0x219, 6B): 写入客户端 g_DungeonMgr+0xfee8，驱动开战面板“每周入场次数 X/3”与建队本地校验 (0x140e0dd50 -> 0x1448511d0)。
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode,
            sequence,
            n537,
            token);

        // N1434 (0x59a, 28B): 写入客户端 g_RaidMgr+0x380，驱动开战面板“每周奖励次数 1/1” (0x140e19ae0 -> 0x1439b2c50(8,0,1))，避免未初始化返回 -1 导致显示 2/1。
        await SendNoticeFrameAsync(
            context,
            Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode,
            sequence,
            n1434,
            token);
    }

    // -------------------------------------------------------------------------
    // Dedicated Legion Handlers (C2042 / C2043 / C2044 / C2045 / C2046 / C2079 / C2058)
    // -------------------------------------------------------------------------

    private sealed class LegionCommandHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryGetCharacter(context, out var account, out var character))
            {
                await SendAckFrameAsync(context, packet.Opcode, packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure(4), token);
                return new("Client110LegionNoCharacter");
            }

            int channelType = ResolveActiveChannelType(context);
            var scope = ResolvePartyScope(runtime, context, account, character);
            var ownState = runtime.GetOrCreateState(account.Account, character.Id);

            return packet.Opcode switch
            {
                Client110LegionPreBakalPackets.LegionStartOpcode => await HandleLegionStartAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionFailOpcode => await HandleLegionFailAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionEnterDungeonOpcode => await HandleLegionEnterAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionRewardEndOpcode => await HandleLegionRewardEndAsync(packet, context, channelType, scope, ownState, token),
                Client110LegionPreBakalPackets.IspinsOperationSelectOpcode => await HandleIspinsOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode => await HandleCloisterOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode => await HandleDuskyOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.PlayerRevivePhaseChangeOpcode => await HandlePhaseReviveAsync(packet, context, scope, character, token),
                _ => throw new ProtocolException($"Unsupported 110CN legion opcode: {packet.Opcode}")
            };
        }

        private async ValueTask<RouteResult> HandleLegionStartAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2042(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);
            var state = scope.AuthoritativeState;

            uint errCode = 0;
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
                errCode = LegionGateErrorCode;

            if (errCode == 0 && runtime.StrictGates)
            {
                foreach (var member in scope.OnlineMembers)
                {
                    long fame = LocalFarmingDungeonRules.Fame(member.Character);
                    lock (member.OwnState.SyncRoot)
                    {
                        if (legionType == (uint)Client110LegionType.Ispins)
                        {
                            if (fame < runtime.Catalog.Ispins.OperationTiers[0].RequiredFame
                                || member.OwnState.IspinsWeeklyEntryUsed >= runtime.Catalog.Ispins.WeeklyEntryLimit)
                                errCode = LegionGateErrorCode;
                        }
                        else if (legionType == (uint)Client110LegionType.DimensionCloister)
                        {
                            if (fame < runtime.Catalog.DimensionCloister.OperationTiers[0].RequiredFame
                                || member.OwnState.CloisterWeeklyEntryUsed >= runtime.Catalog.DimensionCloister.WeeklyEntryLimit)
                                errCode = LegionGateErrorCode;
                        }
                        else if (legionType == (uint)Client110LegionType.DuskyIsland)
                        {
                            if (fame < runtime.Catalog.DuskyIsland.OperationTiers[0].RequiredFame
                                || member.OwnState.DuskyWeeklyEntryUsed >= runtime.Catalog.DuskyIsland.WeeklyEntryLimit)
                                errCode = LegionGateErrorCode;
                        }
                        else
                        {
                            errCode = LegionGateErrorCode;
                        }
                    }
                    if (errCode != 0)
                        break;
                }
            }

            string? fatigueFailAnnouncement = null;
            if (errCode == 0 && legionType is (uint)Client110LegionType.Ispins or (uint)Client110LegionType.DimensionCloister or (uint)Client110LegionType.DuskyIsland)
            {
                string legionName = legionType switch
                {
                    (uint)Client110LegionType.Ispins => "失落之地：伊斯大陆",
                    (uint)Client110LegionType.DimensionCloister => "大魔法师的次元回廊",
                    (uint)Client110LegionType.DuskyIsland => "幽暗岛",
                    _ => "军团地下城"
                };
                uint nextRunCounter;
                lock (state.SyncRoot)
                {
                    nextRunCounter = legionType switch
                    {
                        (uint)Client110LegionType.Ispins => state.IspinsRunCounter + 1u,
                        (uint)Client110LegionType.DimensionCloister => state.CloisterRunCounter + 1u,
                        (uint)Client110LegionType.DuskyIsland => state.DuskyRunCounter + 1u,
                        _ => 1u
                    };
                }
                var targets = new List<Client110EndgameEntryCostHelper.MemberTarget>(scope.OnlineMembers.Count);
                foreach (var member in scope.OnlineMembers)
                {
                    targets.Add(new(
                        member.Context,
                        member.Account.Account,
                        member.Character.Id,
                        member.Character.Name,
                        member.Context.Session.Id == context.Session.Id ? packet.Sequence : (ushort)0));
                }
                var charge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
                    targets,
                    deliveryKeyPrefix: $"legion:{legionType}:{nextRunCounter}:{Guid.NewGuid():N}",
                    contentName: legionName,
                    fatigueCost: 30,
                    requiredTickets: default,
                    optionalTickets: default,
                    freeFatigueTickets: default,
                    missingTicketAnnouncementSuffix: null,
                    now: runtime.Clock(),
                    token: token);
                if (!charge.Success)
                {
                    errCode = LegionGateErrorCode;
                    fatigueFailAnnouncement = charge.FailureAnnouncement;
                }
            }

            uint startOperDeadlineUnix = 0;
            if (errCode == 0)
            {
                lock (state.SyncRoot)
                {
                    state.ManagedEntryAttempt = Guid.Empty;
                    if (legionType == (uint)Client110LegionType.Ispins)
                    {
                        state.IspinsState = LegionContentStateWaitOperSelect;
                        state.IspinsSubState = 1;
                        state.IspinsPhaseIndex = 0;
                        state.IspinsSelectedOper = -1;
                        state.IspinsSelectedCardId = -1;
                        state.IspinsUsedReroll = 0;
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                        state.IspinsOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.IspinsStartedAtUtc = runtime.Clock();
                        state.IspinsRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollIspinsOperCards();
                        Array.Clear(state.IspinsDragonStates);
                        state.IspinsDragonStates[0] = 1;
                    }
                    else if (legionType == (uint)Client110LegionType.DimensionCloister)
                    {
                        state.CloisterState = LegionContentStateWaitOperSelect;
                        state.CloisterSubState = 1;
                        state.CloisterPhaseIndex = 0;
                        state.CloisterSelectedOper = -1;
                        state.CloisterSelectedCardId = -1;
                        state.CloisterUsedRetry = 0;
                        state.CloisterUsedReroll = 0;
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                        state.CloisterOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.CloisterStartedAtUtc = runtime.Clock();
                        state.CloisterRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollCloisterOperCards();
                        Array.Clear(state.CloisterBossStates);
                        short firstBoss = state.CloisterWeeklyBossOrder[0];
                        if (firstBoss is >= 0 and < 5)
                            state.CloisterBossStates[firstBoss] = 1;
                    }
                    else if (legionType == (uint)Client110LegionType.DuskyIsland)
                    {
                        state.DuskyState = LegionContentStateWaitOperSelect;
                        state.DuskySubState = 1;
                        state.DuskyPhaseIndex = 0;
                        state.DuskySelectedOper = -1;
                        state.DuskySelectedCardId = -1;
                        state.DuskyUsedRetry = 0;
                        state.DuskyUsedReroll = 0;
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                        state.DuskyOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.DuskyStartedAtUtc = runtime.Clock();
                        state.DuskyRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollDuskyOperCards(0);
                        Array.Clear(state.DuskyBossStates);
                        Array.Clear(state.DuskyStageSelectedCards);
                        state.DuskyBossStates[0] = 1;
                    }
                    else
                    {
                        errCode = LegionGateErrorCode;
                    }
                }
            }

            if (errCode == 0)
            {
                foreach (var member in scope.OnlineMembers)
                {
                    lock (member.OwnState.SyncRoot)
                    {
                        if (legionType == (uint)Client110LegionType.Ispins)
                        {
                            if (runtime.StrictGates && member.OwnState.IspinsWeeklyEntryUsed < runtime.Catalog.Ispins.WeeklyEntryLimit)
                                member.OwnState.IspinsWeeklyEntryUsed++;
                            if (!runtime.StrictGates)
                                Array.Clear(member.OwnState.IspinsPhaseRewardUsed);
                        }
                        else if (legionType == (uint)Client110LegionType.DimensionCloister)
                        {
                            if (runtime.StrictGates && member.OwnState.CloisterWeeklyEntryUsed < runtime.Catalog.DimensionCloister.WeeklyEntryLimit)
                                member.OwnState.CloisterWeeklyEntryUsed++;
                            if (!runtime.StrictGates)
                                Array.Clear(member.OwnState.CloisterPhaseRewardUsed);
                        }
                        else if (legionType == (uint)Client110LegionType.DuskyIsland)
                        {
                            if (runtime.StrictGates && member.OwnState.DuskyWeeklyEntryUsed < runtime.Catalog.DuskyIsland.WeeklyEntryLimit)
                                member.OwnState.DuskyWeeklyEntryUsed++;
                            if (!runtime.StrictGates)
                                Array.Clear(member.OwnState.DuskyPhaseRewardUsed);
                        }
                    }
                }
            }

            // ACK 2042 (dl!=0 读取 4B error_code，0=成功，0x155=门槛失败弹窗)
            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionStartOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2042(errCode)),
                token);
            if (errCode != 0 && !string.IsNullOrWhiteSpace(fatigueFailAnnouncement))
            {
                await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(fatigueFailAnnouncement), token);
            }

            if (errCode == 0)
            {
                int targetChannel = legionType switch
                {
                    (uint)Client110LegionType.Ispins => runtime.Catalog.Ispins.ChannelType,
                    (uint)Client110LegionType.DimensionCloister => runtime.Catalog.DimensionCloister.ChannelType,
                    (uint)Client110LegionType.DuskyIsland => runtime.Catalog.DuskyIsland.ChannelType,
                    _ => channelType
                };
                await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, targetChannel, runtime, token);

                // 国服原版流程：C2042 开战进入 contentState=6 (WAIT_OPER_SELECT) 后，服务端立即向全队主动推送
                // Class 1 ACK 2046/2079/2142 (action=1, isLocked=0, deadline)，客户端自动弹出翻牌窗并翻开本关卡片。
                (ushort operOpcode, byte[]? operAckBody) = legionType switch
                {
                    (uint)Client110LegionType.Ispins => (
                        Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2046(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    (uint)Client110LegionType.DimensionCloister => (
                        Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2079(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    (uint)Client110LegionType.DuskyIsland => (
                        Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2142(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    _ => ((ushort)0, (byte[]?)null)
                };
                if (operAckBody is not null)
                    await BroadcastAckToPartyAsync(scope, context, senderSequence: 0, operOpcode, operAckBody, token);
            }

            await context.RecordResultAsync("Client110LegionStart", $"type=0x{legionType:X}; err={errCode}; strict={runtime.StrictGates}; members={scope.OnlineMembers.Count}");
            return new(errCode == 0 ? "Client110LegionStarted" : "Client110LegionStartRejected", $"type=0x{legionType:X}; err={errCode}");
        }

        private async ValueTask<RouteResult> HandleLegionFailAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2043(packet.Body);
            uint legionType = ResolveLegionType(0, channelType, runtime.Catalog);

            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.LegionFailOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode),
                    token);
                return new("Client110LegionFailRejected", "Only party leader may abandon legion");
            }

            var state = scope.AuthoritativeState;
            lock (state.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins)
                    state.ResetIspinsRun();
                else if (legionType == (uint)Client110LegionType.DimensionCloister)
                    state.ResetCloisterRun();
                else if (legionType == (uint)Client110LegionType.DuskyIsland)
                    state.ResetDuskyRun();
            }

            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionFailOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2043(result: 0, param: 0)),
                token);

            int targetChannel = legionType switch
            {
                (uint)Client110LegionType.Ispins => runtime.Catalog.Ispins.ChannelType,
                (uint)Client110LegionType.DimensionCloister => runtime.Catalog.DimensionCloister.ChannelType,
                (uint)Client110LegionType.DuskyIsland => runtime.Catalog.DuskyIsland.ChannelType,
                _ => channelType
            };
            await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, targetChannel, runtime, token);

            await context.RecordResultAsync("Client110LegionFail", $"type=0x{legionType:X}; reason={req.Reason}; members={scope.OnlineMembers.Count}");
            return new("Client110LegionFailed", $"reason={req.Reason}");
        }

        private async ValueTask<RouteResult> HandleLegionEnterAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2044(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);

            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.LegionEnterDungeonOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode),
                    token);
                return new("Client110LegionEnterRejected", "Only party leader may enter legion dungeon");
            }

            var state = scope.AuthoritativeState;
            int phase = req.PhaseIndex;
            uint targetDungeon = 0;
            ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit;
            (short OperIndex, short OperParam) duskyEnteringCard = default;
            Guid attempt;
            lock (state.SyncRoot)
            {
                attempt = state.ManagedEntryAttempt == Guid.Empty ? Guid.NewGuid() : Guid.Empty;
                if (attempt != Guid.Empty)
                {
                    state.ManagedEntryAttempt = attempt;
                    switch ((Client110LegionType)legionType)
                    {
                        case Client110LegionType.Ispins:
                            // 从已确认的作战卡取值，整队共用本次进图快照。其他卡片的参数不是药品次数。
                            if (state.IspinsSelectedCardId is 7 or 9)
                            {
                                var pool = IspinsOperationPools[state.IspinsSelectedCardId == 7 ? 1 : 2];
                                consumableLimit = checked((ushort)pool.Single(card => card.OperIndex == state.IspinsSelectedCardId).OperParam);
                            }
                            phase = phase is >= 0 and < 4 ? phase : Math.Clamp(state.IspinsPhaseIndex, 0, 3);
                            if (runtime.Catalog.Ispins.TryGetDragonByIndex(phase, out var dragon))
                                targetDungeon = dragon.DungeonId;
                            break;
                        case Client110LegionType.DimensionCloister:
                            phase = phase is >= 0 and < 3 ? phase : Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                            short bossIndex = state.CloisterWeeklyBossOrder[phase];
                            if (runtime.Catalog.DimensionCloister.TryGetBossByIndex(bossIndex is >= 0 and < 5 ? bossIndex : (short)phase, out var cloisterBoss))
                                targetDungeon = cloisterBoss.DungeonId;
                            break;
                        case Client110LegionType.DuskyIsland:
                            phase = phase is >= 0 and < 3 ? phase : Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                            if (runtime.Catalog.DuskyIsland.TryGetBossByIndex(phase, out var duskyBoss))
                                targetDungeon = duskyBoss.DungeonId;
                            duskyEnteringCard = ResolveEnteringDuskyStageCardLocked(state, phase);
                            break;
                    }
                }
            }

            bool AttemptIsCurrent()
            {
                lock (state.SyncRoot)
                    return state.ManagedEntryAttempt == attempt;
            }

            async ValueTask<bool> PublishLeader(ManagedDungeonEntry entry)
            {
                var ack = EncodeAckFrame(Client110LegionPreBakalPackets.LegionEnterDungeonOpcode, packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2044(0, legionType, phase)));
                entry.Frames.Insert(0, ack);
                return await PublishManagedEntryAsync(entry, token, batch: false);
            }

            Action<ManagedDungeonEntry>? prepareEntryFrames = legionType == (uint)Client110LegionType.DuskyIsland
                ? entry =>
                {
                    // DNF.exe 0xACF350 (OnEnterDungeon) 在收到首房 N29 时立即读取 m_activeOpers 设置 c:operation_1..k 与 c:is_unshackled；
                    // 必须在 N29 之前随进图批次前置下发投影后的最新 N2468，确保首房与切房 100% 拿到本阶段已选卡片。
                    byte[] preEntryN2468 = BuildNotice2468(
                        state,
                        runtime.Catalog,
                        projectedPhase: phase,
                        projectedPhaseCard: duskyEnteringCard,
                        entering: true);
                    entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, entry.Sequence, preEntryN2468));
                }
                : null;

            string? rejection;
            try
            {
                rejection = targetDungeon == 0
                    ? "No dungeon for the requested phase or admission already in progress"
                    : await TryEnterManagedDungeonForPartyAsync(runtime, scope, context, packet.Sequence, targetDungeon,
                        AttemptIsCurrent, PublishLeader, token, BuildLegionTimerNotice(state, legionType, runtime, initialize: false),
                        prepareFrames: prepareEntryFrames, consumableLimit: consumableLimit);
                if (rejection is null)
                {
                    lock (state.SyncRoot)
                    {
                        if (state.ManagedEntryAttempt == attempt)
                            CommitLegionEntry(state, legionType, phase, targetDungeon, attempt, duskyEnteringCard);
                    }
                }
            }
            finally
            {
                lock (state.SyncRoot)
                {
                    if (attempt != Guid.Empty && state.ManagedEntryAttempt == attempt)
                        state.ManagedEntryAttempt = Guid.Empty;
                }
            }

            if (rejection is not null)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.LegionEnterDungeonOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                await context.RecordResultAsync("Client110LegionEnterRejected", rejection);
                return new("Client110LegionEnterRejected", rejection);
            }

            if (legionType == (uint)Client110LegionType.Ispins)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))], token);
            }
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))], token);
            }
            // DuskyIsland 已由 prepareEntryFrames 在首房 N29 之前随入场批次向全队精确下发投影后的最新 N2468，此处不再重复补发。

            string detail = $"type=0x{legionType:X}; phase={phase}; dungeon={targetDungeon}; entered=True; members={scope.OnlineMembers.Count}";
            await context.RecordResultAsync("Client110LegionEnterDungeon", detail);
            return new("Client110LegionEnterAccepted", detail);
        }

        private void CommitLegionEntry(
            CharacterContentState state,
            uint legionType,
            int phase,
            uint targetDungeon,
            Guid attempt,
            (short OperIndex, short OperParam) duskyEnteringCard = default)
        {
            state.ActivePartyRunToken = attempt;
            switch ((Client110LegionType)legionType)
            {
                case Client110LegionType.Ispins:
                    state.IspinsState = LegionContentStateInProgress;
                    state.IspinsOperPromptArmed = false;
                    state.IspinsOperSelectDeadlineUnix = 0;
                    state.IspinsOperPromptDeliveredSessions.Clear();
                    state.IspinsPhaseIndex = phase;
                    state.IspinsDragonStates[phase] = 1;
                    state.IspinsActiveDungeonId = targetDungeon;
                    state.IspinsStartedAtUtc ??= runtime.Clock();
                    break;
                case Client110LegionType.DimensionCloister:
                    state.CloisterState = LegionContentStateInProgress;
                    state.CloisterOperPromptArmed = false;
                    state.CloisterOperSelectDeadlineUnix = 0;
                    state.CloisterOperPromptDeliveredSessions.Clear();
                    state.CloisterPhaseIndex = phase;
                    int boss = state.CloisterWeeklyBossOrder[phase];
                    state.CloisterBossStates[boss is >= 0 and < 5 ? boss : phase] = 1;
                    state.CloisterActiveDungeonId = targetDungeon;
                    state.CloisterStartedAtUtc ??= runtime.Clock();
                    break;
                case Client110LegionType.DuskyIsland:
                    state.DuskyState = LegionContentStateInProgress;
                    state.DuskyOperPromptArmed = false;
                    state.DuskyOperSelectDeadlineUnix = 0;
                    state.DuskyOperPromptDeliveredSessions.Clear();
                    state.DuskyPhaseIndex = phase;
                    state.DuskyBossStates[phase] = 1;
                    state.DuskyActiveDungeonId = targetDungeon;
                    state.DuskyStartedAtUtc ??= runtime.Clock();
                    if (duskyEnteringCard.OperIndex > 0)
                        state.DuskyStageSelectedCards[phase] = duskyEnteringCard;
                    for (int k = phase + 1; k < 3; k++)
                    {
                        if (state.DuskyBossStates[k] < 2)
                            state.DuskyStageSelectedCards[k] = default;
                    }
                    break;
            }
        }

        private static (short OperIndex, short OperParam) ResolveEnteringDuskyStageCardLocked(CharacterContentState state, int phase)
        {
            int safePhase = Math.Clamp(phase, 0, 2);
            if (state.DuskySelectedCardId > 0)
            {
                short tier = state.DuskySelectedOper >= 0
                    ? state.DuskySelectedOper
                    : ResolveDuskyOperTier(state.DuskySelectedCardId, state.DuskyOperCards);
                return (state.DuskySelectedCardId, ResolveDuskyOperParam(state.DuskySelectedCardId, tier, state.DuskyOperCards));
            }
            if (state.DuskyStageSelectedCards[safePhase].OperIndex > 0)
                return state.DuskyStageSelectedCards[safePhase];
            int fallbackSlot = Math.Clamp((int)state.DuskySelectedOper, 0, state.DuskyOperCards.Length - 1);
            return state.DuskyOperCards[fallbackSlot];
        }

        private async ValueTask<RouteResult> HandleLegionRewardEndAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CharacterContentState ownState,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2045(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);
            var state = scope.AuthoritativeState;
            bool inDungeonNow = IsInManagedDungeon(context, runtime.Catalog, out uint activeDungeonId);

            int resolvedPhase;
            short resolvedCloisterBossIdx = -1;
            lock (state.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins)
                {
                    // 110CN 实机在 C39 击杀推进 N2263 phaseIndex 后 10s 才发 C2045，
                    // 客户端携带的 req.PhaseIndex 为推进后的下一阶段（如打完第 3 龙发 phase=3）。
                    // 必须优先按当前/最近激活的真实副本 ID 锁定刚通关的阶段，避免提前把未击杀的下一条龙标为已通关。
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.IspinsActiveDungeonId;
                    resolvedPhase = dungeonId != 0 && runtime.Catalog.Ispins.TryGetDragonByDungeon(dungeonId, out var dragon)
                        ? dragon.DragonIndex
                        : (req.PhaseIndex is >= 0 and < 4 ? req.PhaseIndex : Math.Clamp(state.IspinsPhaseIndex, 0, 3));

                    state.IspinsPhaseRewardUsed[resolvedPhase] = 1;
                    state.IspinsDragonStates[resolvedPhase] = 2;
                    if (state.IspinsDragonStates.All(s => s >= 2))
                    {
                        if (!inDungeonNow)
                            state.ResetIspinsRun();
                        else
                        {
                            state.IspinsState = LegionContentStateFinished;
                            state.IspinsSubState = 0;
                            state.IspinsOperPromptArmed = false;
                            state.IspinsOperSelectDeadlineUnix = 0;
                            state.IspinsOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else if (legionType == (uint)Client110LegionType.DimensionCloister)
                {
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.CloisterActiveDungeonId;
                    if (dungeonId != 0 && runtime.Catalog.DimensionCloister.TryGetBossByDungeon(dungeonId, out var boss))
                    {
                        resolvedCloisterBossIdx = (short)boss.BossIndex;
                        resolvedPhase = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        for (int i = 0; i < 3; i++)
                        {
                            if (state.CloisterWeeklyBossOrder[i] == boss.BossIndex)
                            {
                                resolvedPhase = i;
                                break;
                            }
                        }
                    }
                    else
                    {
                        resolvedPhase = req.PhaseIndex is >= 0 and < 3 ? req.PhaseIndex : Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        resolvedCloisterBossIdx = state.CloisterWeeklyBossOrder[resolvedPhase];
                        if (resolvedCloisterBossIdx is < 0 or >= 5)
                            resolvedCloisterBossIdx = (short)resolvedPhase;
                    }

                    state.CloisterPhaseRewardUsed[resolvedPhase] = 1;
                    if (resolvedCloisterBossIdx is >= 0 and < 5)
                        state.CloisterBossStates[resolvedCloisterBossIdx] = 2;
                    if (state.AreAllCloisterBossesCleared())
                    {
                        if (!inDungeonNow)
                            state.ResetCloisterRun();
                        else
                        {
                            state.CloisterState = LegionContentStateFinished;
                            state.CloisterSubState = 0;
                            state.CloisterOperPromptArmed = false;
                            state.CloisterOperSelectDeadlineUnix = 0;
                            state.CloisterOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else if (legionType == (uint)Client110LegionType.DuskyIsland)
                {
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.DuskyActiveDungeonId;
                    resolvedPhase = dungeonId != 0 && runtime.Catalog.DuskyIsland.TryGetBossByDungeon(dungeonId, out var boss)
                        ? boss.BossIndex
                        : (req.PhaseIndex is >= 0 and < 3 ? req.PhaseIndex : Math.Clamp(state.DuskyPhaseIndex, 0, 2));

                    state.DuskyPhaseRewardUsed[resolvedPhase] = 1;
                    state.DuskyBossStates[resolvedPhase] = 2;
                    if (state.DuskyBossStates.All(s => s >= 2))
                    {
                        if (!inDungeonNow)
                            state.ResetDuskyRun();
                        else
                        {
                            state.DuskyState = LegionContentStateFinished;
                            state.DuskySubState = 0;
                            state.DuskyOperPromptArmed = false;
                            state.DuskyOperSelectDeadlineUnix = 0;
                            state.DuskyOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else
                {
                    resolvedPhase = req.PhaseIndex;
                }
            }

            lock (ownState.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins && resolvedPhase is >= 0 and < 4)
                    ownState.IspinsPhaseRewardUsed[resolvedPhase] = 1;
                else if (legionType == (uint)Client110LegionType.DimensionCloister && resolvedPhase is >= 0 and < 3)
                    ownState.CloisterPhaseRewardUsed[resolvedPhase] = 1;
                else if (legionType == (uint)Client110LegionType.DuskyIsland && resolvedPhase is >= 0 and < 3)
                    ownState.DuskyPhaseRewardUsed[resolvedPhase] = 1;
            }

            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionRewardEndOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2045(0, legionType, req.PhaseIndex, req.BossId)),
                token);

            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                packet.Sequence, BuildNotice2262(ownState, runtime.Catalog, runtime.StrictGates, state), token);

            if (legionType == (uint)Client110LegionType.Ispins)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, packet.Sequence, BuildNotice2263(state, runtime.Catalog), token);
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, packet.Sequence, BuildNotice2322(state, runtime.Catalog), token);
            else if (legionType == (uint)Client110LegionType.DuskyIsland)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, packet.Sequence, BuildNotice2468(state, runtime.Catalog), token);

            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
            await context.RecordResultAsync("Client110LegionRewardEnd", $"type=0x{legionType:X}; phase={req.PhaseIndex}; boss={req.BossId}");
            return new("Client110LegionRewardEnded", $"type=0x{legionType:X}; phase={req.PhaseIndex}");
        }

        private uint ComputeOperSelectDeadlineUnix(uint limitSeconds)
            => Client110LegionPreBakalModule.ComputeOperSelectDeadlineUnix(runtime.Clock, limitSeconds);

        private async ValueTask<RouteResult> HandleIspinsOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2046(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110IspinsOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT
                {
                    short targetTier = ResolveIspinsOperTier(req.OperIndex, state.IspinsOperCards);
                    short wireCardId = ResolveIspinsOperCardId(req.OperIndex, targetTier, state.IspinsOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.Ispins.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.IspinsSelectedCardId;
                    }
                    else
                    {
                        state.IspinsSelectedOper = targetTier;
                        state.IspinsSelectedCardId = wireCardId;
                        // DNF.exe 0x1411ceeb6 实证：确认选卡后切为 contentState=2 (IN_PROGRESS)，客户端才解锁“进入地下城”发 C2044。
                        state.IspinsState = LegionContentStateInProgress;
                        state.IspinsSubState = Math.Max(state.IspinsSubState, 1u);
                        state.IspinsPhaseIndex = Math.Clamp(state.IspinsPhaseIndex, 0, 3);
                        state.IspinsStartedAtUtc ??= runtime.Clock();
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        if (state.IspinsDragonStates[state.IspinsPhaseIndex] == 0)
                            state.IspinsDragonStates[state.IspinsPhaseIndex] = 1;
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_REROLL
                {
                    state.IspinsUsedReroll++;
                    state.IspinsState = LegionContentStateWaitOperSelect;
                    state.IspinsSelectedOper = -1;
                    state.IspinsSelectedCardId = -1;
                    state.RollIspinsOperCards();
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                    state.IspinsOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.IspinsSelectedOper >= 0 && state.IspinsSelectedCardId > 0)
                    {
                        selected = state.IspinsSelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.IspinsState != LegionContentStateIdle)
                            state.IspinsState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                        state.IspinsOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue);
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110IspinsOperRejected", $"oper={req.OperIndex}");
            }

            // DNF.exe 0x1411dff37 / 0x1411dfd3b 实证：打开/刷新选牌（action != 2）必须先同步 N2263(contentState=6 + 最新卡池) 再发 ACK2046(isLocked=0)。
            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))], token);
            }

            byte[] ack2046Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2046(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    ack2046Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence,
                    ack2046Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.IspinsOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2264(selected, result: 1)),
                    (Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110IspinsOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110IspinsOperSelected", $"action={req.Action}; oper={selected}");
        }

        private async ValueTask<RouteResult> HandleCloisterOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2079(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110CloisterOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT (0..3 或真实 PVF 卡片 ID 1..9，含超越难度 9)
                {
                    short targetTier = ResolveCloisterOperTier(req.OperIndex, state.CloisterOperCards);
                    short wireCardId = ResolveCloisterOperCardId(req.OperIndex, targetTier, state.CloisterOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.DimensionCloister.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.CloisterSelectedCardId;
                    }
                    else
                    {
                        state.CloisterSelectedOper = targetTier;
                        state.CloisterSelectedCardId = wireCardId;
                        state.CloisterState = LegionContentStateInProgress;
                        state.CloisterSubState = Math.Max(state.CloisterSubState, 1u);
                        state.CloisterPhaseIndex = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        state.CloisterStartedAtUtc ??= runtime.Clock();
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_OR_RESET (变更记忆，写入 N2322+0x69 与 ACK2079+0x11)
                {
                    state.CloisterUsedReroll++;
                    state.CloisterState = LegionContentStateWaitOperSelect;
                    state.CloisterSelectedOper = -1;
                    state.CloisterSelectedCardId = -1;
                    state.RollCloisterOperCards();
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                    state.CloisterOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.CloisterSelectedOper >= 0 && state.CloisterSelectedCardId > 0)
                    {
                        selected = state.CloisterSelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.CloisterState != LegionContentStateIdle)
                            state.CloisterState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                        state.CloisterOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = state.CloisterUsedReroll;
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110CloisterOperRejected", $"oper={req.OperIndex}");
            }

            // DNF.exe 0x140e50977..0x140e5099a 实证：打开/刷新选牌（action != 2）先同步 N2322(contentState=6 + 最新卡池) 再全队广播 ACK2079(isLocked=0)。
            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))], token);
            }

            byte[] ack2079Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2079(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    ack2079Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence,
                    ack2079Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.DimensionCloisterOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2323(selected, result: 1)),
                    (Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110CloisterOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110CloisterOperSelected", $"action={req.Action}; oper={selected}");
        }

        private async ValueTask<RouteResult> HandleDuskyOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2142(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110DuskyOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT (0..3 或真实 PVF 卡片 ID 1..30，含因果毁灭 15/16/17)
                {
                    short targetTier = ResolveDuskyOperTier(req.OperIndex, state.DuskyOperCards);
                    short wireCardId = ResolveDuskyOperCardId(req.OperIndex, targetTier, state.DuskyOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.DuskyIsland.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.DuskySelectedCardId;
                    }
                    else
                    {
                        int phaseIdx = Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                        short wireParam = ResolveDuskyOperParam(wireCardId, targetTier, state.DuskyOperCards);
                        state.DuskySelectedOper = targetTier;
                        state.DuskySelectedCardId = wireCardId;
                        state.DuskyStageSelectedCards[phaseIdx] = (wireCardId, wireParam);
                        for (int k = phaseIdx + 1; k < 3; k++)
                        {
                            if (state.DuskyBossStates[k] < 2)
                                state.DuskyStageSelectedCards[k] = default;
                        }
                        state.DuskyState = LegionContentStateInProgress;
                        state.DuskySubState = Math.Max(state.DuskySubState, 1u);
                        state.DuskyPhaseIndex = phaseIdx;
                        state.DuskyStartedAtUtc ??= runtime.Clock();
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_OR_RESET (重新选择，写入 N2468+0x77 与 ACK2142+0x11)
                {
                    int phaseIdx = Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                    state.DuskyUsedReroll++;
                    state.DuskyState = LegionContentStateWaitOperSelect;
                    state.DuskySelectedOper = -1;
                    state.DuskySelectedCardId = -1;
                    if (state.DuskyBossStates[phaseIdx] < 2)
                        state.DuskyStageSelectedCards[phaseIdx] = default;
                    state.RollDuskyOperCards(phaseIdx);
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                    state.DuskyOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.DuskySelectedOper >= 0 && state.DuskySelectedCardId > 0)
                    {
                        selected = state.DuskySelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.DuskyState != LegionContentStateIdle)
                            state.DuskyState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                        state.DuskyOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = state.DuskyUsedReroll;
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110DuskyOperRejected", $"oper={req.OperIndex}");
            }

            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, BuildNotice2468(state, runtime.Catalog))], token);
            }

            byte[] ack2142Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2142(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    ack2142Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence,
                    ack2142Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.DuskyIslandOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2469(selected, result: 1)),
                    (Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, BuildNotice2468(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110DuskyOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110DuskyOperSelected", $"action={req.Action}; oper={selected}");
        }

        private static short ResolveCloisterOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            return requested switch
            {
                >= 0 and <= 3 => requested,
                4 => 1,
                >= 5 and <= 8 => 2,
                9 => 3,
                _ => 0
            };
        }

        private static short ResolveCloisterOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 9)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }

        private static short ResolveDuskyOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            return requested switch
            {
                >= 0 and <= 3 => requested,
                4 or >= 18 and <= 21 => 0,
                5 or 6 or 11 or 12 or 22 or 23 or 28 or 29 => 1,
                >= 7 and <= 10 or 13 or >= 24 and <= 27 or 30 => 2,
                >= 15 and <= 17 => 3,
                _ => 0
            };
        }

        private static short ResolveDuskyOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 30)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }

        private static short ResolveDuskyOperParam(short cardId, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == cardId)
                    return currentCards[i].OperParam;
            }
            for (int pool = 0; pool < DuskyOperationPools.Length; pool++)
            {
                var candidates = DuskyOperationPools[pool];
                for (int j = 0; j < candidates.Length; j++)
                {
                    if (candidates[j].OperIndex == cardId)
                        return candidates[j].OperParam;
                }
            }
            if (cardId is >= 15 and <= 17)
                return 0;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperParam;
        }

        private static short ResolveIspinsOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            // 兼容客户端或单元测试传槽位索引 (0/1/2) 或 stolenlandispins.etc 卡片 index (1..3=>池0, 4..7=>池1, 8..11=>池2)
            return requested switch
            {
                >= 0 and <= 2 => requested,
                3 => 0,
                >= 4 and <= 7 => 1,
                >= 8 and <= 11 => 2,
                _ => 0
            };
        }

        private static short ResolveIspinsOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            // 110CN ACK2046 (0x1411cfdb0) 与 N2264 (0x1411dbdd0) 必须原样回传真实卡片 ID，不能压成 0..2 档位索引。
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 11)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }

        private static async ValueTask<RouteResult> HandlePhaseReviveAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            LocalCharacter character,
            CancellationToken token)
        {
            Client110LegionPreBakalPackets.ReadC2058(packet.Body);
            bool stateCleared = false;
            bool emitReviveNotice = false;
            try
            {
                var effect = await context.Session.SubmitAsync(new LocalPhaseRevivalCommand(character.Id), token);
                // LocalRevivalStatus.Replay 表示角色本来就存活（run.Death == null），绝不能下发 N32 否则客户端会清空自身 Buff。
                stateCleared = effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Revived };
                emitReviveNotice = stateCleared;
            }
            catch (NotSupportedException)
            {
                // 轻量协议测试夹具未挂载 LocalRevivalExecutor 时仍安全发 N32。
                emitReviveNotice = true;
            }

            // 仅对确实阵亡并被阶段复活的角色下发 N32；存活角色绝不发 N32，避免客户端重置清空自身 Buff。
            if (emitReviveNotice)
            {
                byte[] n32 = LocalRevivalPackets.State(character.Id, alive: true);
                await SendNoticeFrameAsync(context, 32, packet.Sequence, n32, token);
                BroadcastLifeStateToPartyPeers(scope, context, n32);
            }
            await context.RecordResultAsync("Client110LegionPhaseRevive", $"character={character.Id}; cleared={stateCleared}; sentN32={emitReviveNotice}");
            return new("Client110LegionPhaseRevived", $"cleared={stateCleared}; sentN32={emitReviveNotice}");
        }
    }

    // -------------------------------------------------------------------------
    // Pre-Bakal Start Handler (C2064 -> ACK 2064 + N2290 + N2291)
    // -------------------------------------------------------------------------

    private sealed class PreBakalStartHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110LegionPreBakalPackets.ReadC2064(packet.Body);

            if (!TryGetCharacter(context, out var account, out var character))
            {
                byte[] fail = Client110LegionPreBakalPackets.WrapClass1AckFailure(
                    (ushort)PreBakalMemberCheckError,
                    Client110LegionPreBakalPackets.Ack2064Failure(PreBakalMemberCheckError, [LegionGateErrorCode, 0, 0, 0]));
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.PreBakalStartOpcode, packet.Sequence, fail, token);
                return new("Client110PreBakalNoCharacter");
            }

            var scope = ResolvePartyScope(runtime, context, account, character);
            var state = scope.AuthoritativeState;
            bool alreadyStarting;
            lock (state.SyncRoot)
                alreadyStarting = state.PreBakalState == PreBakalStateStarting;

            uint[] memberErrors = new uint[4];
            if (!scope.IsSenderLeader)
                memberErrors[0] = LegionGateErrorCode;
            else if (!alreadyStarting)
                CheckPreBakalEntryGates(scope, runtime, memberErrors);

            if (memberErrors.Any(error => error != 0))
            {
                byte[] failBody = Client110LegionPreBakalPackets.WrapClass1AckFailure(
                    (ushort)PreBakalMemberCheckError,
                    Client110LegionPreBakalPackets.Ack2064Failure(PreBakalMemberCheckError, memberErrors));
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.PreBakalStartOpcode, packet.Sequence, failBody, token);
                await context.RecordResultAsync("Client110PreBakalStartRejected", $"memberErrs={string.Join(',', memberErrors)}");
                return new("Client110PreBakalStartRejected", $"memberErr={memberErrors.FirstOrDefault(e => e != 0)}");
            }

            if (alreadyStarting)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.PreBakalStartOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2064Success()),
                    token);
                await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
                return new("Client110PreBakalStartCountdownReplay");
            }

            bool useCountdown = runtime.PreBakalStartCountdownMs > 0;
            uint countdownSeconds = useCountdown
                ? (uint)Math.Max(1, (runtime.PreBakalStartCountdownMs + 999) / 1000)
                : 0u;
            Guid runToken;
            lock (state.SyncRoot)
            {
                state.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                state.PreBakalState = useCountdown ? PreBakalStateStarting : PreBakalStateInProgress;
                if (useCountdown && scope.Roster is null)
                    state.PreBakalSoloCountdownOwner = context.Session;
                state.PreBakalSubState = 1;
                state.PreBakalCountdownSeconds = countdownSeconds;
                state.PreBakalStartedAtUtc = useCountdown ? null : runtime.Clock();
                state.PreBakalReenterCooldownEndUnix = 0;
                state.PreBakalRunCounter++;
                runToken = Guid.NewGuid();
                state.ActivePartyRunToken = runToken;
            }

            if (!useCountdown)
                ChargePreBakalEntryCounts(scope, runtime);

            try
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.PreBakalStartOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2064Success()),
                    token);
                await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
            }
            finally
            {
                if (useCountdown)
                    SchedulePreBakalStartCountdown(scope, context, runToken, runtime);
            }

            await context.RecordResultAsync("Client110PreBakalStarted",
                $"character={character.Id}; strict={runtime.StrictGates}; members={scope.OnlineMembers.Count}; countdownMs={runtime.PreBakalStartCountdownMs}");
            return new("Client110PreBakalStarted", useCountdown ? $"countdownMs={runtime.PreBakalStartCountdownMs}" : null);
        }

        private static void CheckPreBakalEntryGates(LegionPartyScope scope, RuntimeState runtime, uint[] errors)
        {
            if (!runtime.StrictGates)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                int slot = Math.Clamp((int)member.Slot, 0, errors.Length - 1);
                long fame = LocalFarmingDungeonRules.Fame(member.Character);
                lock (member.OwnState.SyncRoot)
                {
                    if (fame < runtime.Catalog.PreBakal.RequiredFame)
                        errors[slot] = LegionGateErrorCode;
                    else if (member.OwnState.PreBakalWeeklyEntryUsed >= runtime.Catalog.PreBakal.WeeklyEntryLimit)
                        errors[slot] = PreBakalWeeklyCountError;
                }
            }
        }

        private static void ChargePreBakalEntryCounts(LegionPartyScope scope, RuntimeState runtime)
        {
            if (!runtime.StrictGates)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                lock (member.OwnState.SyncRoot)
                {
                    if (member.OwnState.PreBakalWeeklyEntryUsed < runtime.Catalog.PreBakal.WeeklyEntryLimit)
                        member.OwnState.PreBakalWeeklyEntryUsed++;
                }
            }
        }

        private static void SchedulePreBakalStartCountdown(
            LegionPartyScope initialScope, RouteContext leaderContext, Guid expectedRunToken, RuntimeState runtime)
        {
            var state = initialScope.AuthoritativeState;
            CancellationTokenSource source;
            CancellationToken ct;
            lock (state.SyncRoot)
            {
                if (state.PreBakalState != PreBakalStateStarting || state.ActivePartyRunToken != expectedRunToken)
                    return;

                source = new CancellationTokenSource();
                ct = source.Token;
                state.PreBakalStartCountdownCts = source;
            }

            _ = Task.Run(async () =>
            {
                RouteContext? activeLeader = null;
                LegionPartyScope? scope = null;
                string reason = "The initiating character or party is no longer available";
                try
                {
                    await Task.Delay(runtime.PreBakalStartCountdownMs, ct).ConfigureAwait(false);
                    (activeLeader, scope) = ResolveCountdownLeader(initialScope, leaderContext, runtime);
                    if (activeLeader is not null && scope is not null)
                    {
                        var errors = new uint[4];
                        CheckPreBakalEntryGates(scope, runtime, errors);
                        if (errors.Any(error => error != 0))
                        {
                            reason = $"Member entry gates changed: {string.Join(',', errors)}";
                            return;
                        }

                        bool IsCurrent()
                        {
                            lock (state.SyncRoot)
                                return state.ActivePartyRunToken == expectedRunToken && state.PreBakalState == PreBakalStateStarting;
                        }

                        var (info, gauge) = BuildPreBakalNotices(state, runtime, entering: true);
                        void PrepareFrames(ManagedDungeonEntry entry)
                        {
                            entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info));
                            entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge));
                        }

                        var failure = await TryEnterManagedDungeonForPartyAsync(runtime, scope, activeLeader, 0,
                            runtime.Catalog.PreBakal.DungeonId, IsCurrent, entry => PublishManagedEntryAsync(entry, ct), ct,
                            prepareFrames: PrepareFrames).ConfigureAwait(false);
                        if (failure is not null)
                        {
                            reason = failure;
                            return;
                        }

                        lock (state.SyncRoot)
                        {
                            if (!IsCurrent())
                                return;

                            state.PreBakalStartCountdownCts = null;
                            state.PreBakalSoloCountdownOwner = null;
                            state.PreBakalCountdownSeconds = 0;
                            state.PreBakalState = PreBakalStateInProgress;
                            state.PreBakalStartedAtUtc = runtime.Clock();
                        }

                        ChargePreBakalEntryCounts(scope, runtime);
                        await activeLeader.RecordResultAsync("Client110PreBakalCountdownAutoEntered",
                            $"members={scope.OnlineMembers.Count}").ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException ex)
                {
                    reason = ex.Message;
                }
                catch (Exception ex)
                {
                    reason = ex.ToString();
                }
                finally
                {
                    bool canceled = false;
                    lock (state.SyncRoot)
                    {
                        if (ReferenceEquals(state.PreBakalStartCountdownCts, source))
                        {
                            state.PreBakalStartCountdownCts = null;
                            state.PreBakalSoloCountdownOwner = null;
                            state.PreBakalCountdownSeconds = 0;
                            state.PreBakalState = PreBakalStateIdle;
                            state.PreBakalSubState = 0;
                            state.ActivePartyRunToken = Guid.Empty;
                            canceled = true;
                        }
                    }
                    source.Dispose();

                    if (canceled)
                    {
                        (activeLeader, scope) = ResolveCountdownLeader(initialScope, leaderContext, runtime);
                        var diagnosticContext = activeLeader ?? leaderContext;
                        await diagnosticContext.RecordResultAsync("Client110PreBakalCountdownCanceled", reason).ConfigureAwait(false);
                        if (activeLeader is not null && scope is not null)
                            await BroadcastPreBakalPanelsAsync(scope, activeLeader, 0, runtime, CancellationToken.None, includeCounts: true);
                    }
                }
            });
        }

        private static (RouteContext? Leader, LegionPartyScope? Scope) ResolveCountdownLeader(
            LegionPartyScope initialScope, RouteContext originalLeader, RuntimeState runtime)
        {
            var candidates = initialScope.Roster is null
                ? [originalLeader]
                : initialScope.OnlineMembers.Select(member => member.Context)
                    .Concat(originalLeader.OnlinePeers?.Invoke() ?? [])
                    .DistinctBy(peer => peer.Session.Id);
            foreach (var candidate in candidates)
            {
                if (!candidate.Session.Snapshot.Active || candidate.ChannelId != originalLeader.ChannelId
                    || !TryGetCharacter(candidate, out var account, out var character))
                    continue;

                var scope = ResolvePartyScope(runtime, candidate, account, character);
                if (scope.IsSenderLeader && scope.Roster?.Generation == initialScope.Roster?.Generation
                    && ReferenceEquals(scope.AuthoritativeState, initialScope.AuthoritativeState))
                    return (candidate, scope);
            }

            return (null, null);
        }
    }

    // -------------------------------------------------------------------------
    // Party Movie Skip Handler (C1645)
    // -------------------------------------------------------------------------

    private sealed class PartyMovieSkipHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC1645(packet.Body);
            int channelType = ResolveActiveChannelType(context);

            // 110CN 全屏过场窗 0x642（军团 / 机械崛起：开战 / 巴卡尔 / 其他副本）跳过同步：
            // 收到 C1645(skip!=0) 时统一向单人或小队全员广播 0B N1660 (DNF.exe 0x39a8f70 -> 0x37d9b50)，确保按 ESC 立即关闭电影窗。
            if (context.Client110Bridge && req.SkipFlag != 0)
            {
                if (TryGetCharacter(context, out var skipAccount, out var skipChar))
                {
                    var skipScope = ResolvePartyScope(runtime, context, skipAccount, skipChar);
                    await BroadcastNoticesToPartyAsync(
                        skipScope,
                        context,
                        packet.Sequence,
                        [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])],
                        token);
                }
                else
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, packet.Sequence, [], token);
                }
            }

            // 机械崛起：开战胜利动画（state=3, subState=1）播完或跳过后客户端发送 C1645(0x66d)：
            // DNF.exe 0xe1be9a 实证客户端在胜利态不会自行发 C72 回城，必须由服务端推进至 state=5 (PreBakalStateReward)
            // 并主动将单人/全队安全传回等待区 (161, 2)（先补发 N2292 再发 N2290(state=5) + Area/Town(161, 2)），
            // 确保客户端回到城镇态满足 0xe16bf5/0xe16c2f/0xe1a320/0xe1f837 全部条件自动弹出 0x229 开战结算翻牌面板！
            if ((channelType == runtime.Catalog.PreBakal.ChannelType
                    || (IsInManagedDungeon(context, runtime.Catalog, out uint dgn) && dgn == runtime.Catalog.PreBakal.DungeonId))
                && TryGetCharacter(context, out var account, out var character))
            {
                var scope = ResolvePartyScope(runtime, context, account, character);
                var state = scope.AuthoritativeState;
                bool shouldReturnForReward = false;
                lock (state.SyncRoot)
                {
                    if (state.PreBakalState is PreBakalStateCleared or PreBakalStateReward
                        && state.PreBakalSubState != PreBakalSubStateFailure)
                    {
                        shouldReturnForReward = true;
                    }
                }
                if (shouldReturnForReward)
                {
                    await ReturnPartyToPreBakalWaitingAreaAsync(
                        scope,
                        context,
                        packet.Sequence,
                        runtime,
                        token,
                        targetState: PreBakalStateReward,
                        targetSubState: PreBakalSubStateVictory,
                        includeCounts: true);
                }
            }

            await context.RecordResultAsync("Client110PartyMovieSkip", $"skip={req.SkipFlag}; channel={channelType}");
            return new("Client110PartyMovieSkipped", $"skip={req.SkipFlag}");
        }
    }

    // -------------------------------------------------------------------------
    // Gentle Pass-Through Wrapper (C4/C15/C16/C35/C36/C37/C39/C45/C72/C117)
    // Zero side-effects on ordinary channels & ordinary dungeons!
    // -------------------------------------------------------------------------

    private sealed class PassThroughSyncWrapper(IFrameHandler inner, RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            int channelBefore = ResolveActiveChannelType(context);
            bool inManagedBefore = IsInManagedDungeon(context, runtime.Catalog, out uint dungeonBefore);
            bool clearedBefore = context.Session.Snapshot.Get<LocalDungeonState>()?.DungeonCleared == true;

            // 快速判定是否与频道 81/84/83/91 或对应副本相关；完全无关时 100% 透传零介入！
            uint? requestedDungeon = TryPeekRequestedDungeon(packet);
            bool requestedManaged = requestedDungeon is uint reqId
                && (runtime.Catalog.Ispins.IsLegionDungeon(reqId)
                    || runtime.Catalog.DimensionCloister.IsCloisterDungeon(reqId)
                    || runtime.Catalog.DuskyIsland.IsDuskyDungeon(reqId)
                    || reqId == runtime.Catalog.PreBakal.DungeonId);

            // 机械崛起：开战（ch82, 100003219）进图门禁（超时/撤退重进冷却）与多人组队 N26 Host + 整队共进 + 已清房间进度继承
            if (packet.Opcode is 15 or 16
                && requestedDungeon == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var preAccount, out var preCharacter))
            {
                var preScope = ResolvePartyScope(runtime, context, preAccount, preCharacter);
                if (await TryHandlePreBakalTimeoutAsync(preScope, context, packet.Sequence, runtime, token))
                {
                    byte[] timeoutReject = packet.Opcode == 16
                        ? Client110DungeonPackets.EnterRejected(4)
                        : Client110DungeonPackets.SelectRejected(4);
                    await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, timeoutReject, token);
                    return new("Client110PreBakalTimeoutEntryRejected");
                }

                uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
                uint cooldownRemain = 0u;
                lock (preScope.AuthoritativeState.SyncRoot)
                {
                    if (runtime.StrictGates
                        && preScope.AuthoritativeState.PreBakalState == PreBakalStateInProgress
                        && preScope.AuthoritativeState.PreBakalReenterCooldownEndUnix > nowUnix)
                    {
                        cooldownRemain = preScope.AuthoritativeState.PreBakalReenterCooldownEndUnix - nowUnix;
                    }
                }
                if (cooldownRemain > 0u)
                {
                    byte[] cdReject = packet.Opcode == 16
                        ? Client110DungeonPackets.EnterRejected(4)
                        : Client110DungeonPackets.SelectRejected(4);
                    await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, cdReject, token);
                    await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement($"机械崛起：开战撤退冷却中，请等待 {cooldownRemain} 秒后再次入场。"), token);
                    return new("Client110PreBakalReenterCooldownRejected", $"remain={cooldownRemain}");
                }

                if (preScope.IsMultiMemberParty)
                {
                    if (!preScope.IsSenderLeader)
                    {
                        byte[] rejectBody = packet.Opcode == 16
                            ? Client110DungeonPackets.EnterRejected(4)
                            : Client110DungeonPackets.SelectRejected(4);
                        await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, rejectBody, token);
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("仅队长可带领队伍进入机械崛起：开战。"), token);
                        return new("Client110PreBakalPartyEntryLeaderOnly");
                    }

                    if (packet.Opcode == 15)
                    {
                        var capturedSelect = new List<byte[]>();
                        var captureSelectCtx = context with
                        {
                            SendAsync = (frame, _) =>
                            {
                                capturedSelect.Add(frame);
                                return ValueTask.CompletedTask;
                            }
                        };
                        var selectResult = await inner.HandleAsync(packet, captureSelectCtx, token);
                        var ctxLeader110 = Client110DungeonModule.WithBridgeFlag(context);
                        bool injectedPartyPreN27 = false;
                        foreach (var frame in capturedSelect)
                        {
                            if (!injectedPartyPreN27)
                            {
                                var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                                if (decoded.Class == 0 && decoded.Opcode == 27)
                                {
                                    // 对齐 LocalPartyDungeonHost 与 TryEnterManagedDungeonForPartyAsync：
                                    // 必须在 N27 之前向队长下发队友 N2(Mode0+PeerMode1)、全队 N3 与 N26 Host，
                                    // 确保撤退重进开战时客户端在 N27 前完成队友 CDungeonCharacter 与 Host 槽位注册。
                                    foreach (var member in preScope.OnlineMembers)
                                    {
                                        if (member.Context.Session == context.Session)
                                            continue;
                                        var peerView = LocalEntryModule.View(member.Character);
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            2,
                                            packet.Sequence,
                                            LocalActorProjection.Client110Mode0(ctxLeader110, member.Context.Session.Snapshot, peerView),
                                            token);
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            2,
                                            packet.Sequence,
                                            LocalActorProjection.Client110PeerMode1(ctxLeader110, member.Context.Session.Snapshot, member.Context.Session.Id, peerView),
                                            token);
                                    }
                                    foreach (var member in preScope.OnlineMembers)
                                    {
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            3,
                                            packet.Sequence,
                                            LocalDungeonPackets.State(member.Character.Id),
                                            token);
                                    }
                                    await SendNoticeFrameAsync(
                                        ctxLeader110,
                                        26,
                                        packet.Sequence,
                                        LocalPartyP2pPackets.Host(preScope.LeaderSlot),
                                        token);
                                    injectedPartyPreN27 = true;
                                }
                            }
                            await context.SendAsync(frame, token);
                        }
                        return selectResult;
                    }

                    if (packet.Opcode == 16)
                    {
                        var captured = new List<byte[]>();
                        var captureCtx = context with
                        {
                            SendAsync = (frame, _) =>
                            {
                                captured.Add(frame);
                                return ValueTask.CompletedTask;
                            }
                        };
                        var enterResult = await inner.HandleAsync(packet, captureCtx, token);
                        bool enteredNow = IsInManagedDungeon(context, runtime.Catalog, out uint enteredId)
                            && enteredId == runtime.Catalog.PreBakal.DungeonId;

                        ImmutableArray<(byte X, byte Y)> inheritedCleared = [];
                        if (enteredNow)
                        {
                            var authState = preScope.AuthoritativeState;
                            lock (authState.SyncRoot)
                            {
                                if (!runtime.StrictGates && authState.PreBakalState != PreBakalStateInProgress)
                                {
                                    authState.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                                    authState.PreBakalState = PreBakalStateInProgress;
                                    authState.PreBakalSubState = 1;
                                    authState.PreBakalStartedAtUtc = runtime.Clock();
                                    authState.PreBakalRunCounter++;
                                }
                                if (authState.ActivePartyRunToken == Guid.Empty)
                                    authState.ActivePartyRunToken = Guid.NewGuid();
                                inheritedCleared = authState.GetPreBakalClearedRoomsSnapshot();
                            }

                            var ctxLeader110 = Client110DungeonModule.WithBridgeFlag(context);
                            foreach (var member in preScope.OnlineMembers)
                            {
                                if (member.Context.Session == context.Session)
                                    continue;
                                var peerView = LocalEntryModule.View(member.Character);
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    2,
                                    packet.Sequence,
                                    LocalActorProjection.Client110Mode0(ctxLeader110, member.Context.Session.Snapshot, peerView),
                                    token);
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    2,
                                    packet.Sequence,
                                    LocalActorProjection.Client110PeerMode1(ctxLeader110, member.Context.Session.Snapshot, member.Context.Session.Id, peerView),
                                    token);
                            }
                            foreach (var member in preScope.OnlineMembers)
                            {
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    3,
                                    packet.Sequence,
                                    LocalDungeonPackets.State(member.Character.Id),
                                    token);
                            }
                            await SendNoticeFrameAsync(
                                ctxLeader110,
                                26,
                                packet.Sequence,
                                LocalPartyP2pPackets.Host(preScope.LeaderSlot),
                                token);
                        }

                        foreach (var frame in captured)
                            await context.SendAsync(frame, token);

                        if (enteredNow)
                        {
                            var ctxLeader110After = Client110DungeonModule.WithBridgeFlag(context);
                            foreach (var member in preScope.OnlineMembers)
                            {
                                await SendNoticeFrameAsync(
                                    ctxLeader110After,
                                    3,
                                    packet.Sequence,
                                    LocalDungeonPackets.State(member.Character.Id),
                                    token);
                            }
                            var leaderRun = context.Session.Snapshot.Get<LocalDungeonState>();
                            LocalDungeonPlanningIdentity? sharedIdentity = leaderRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                                ? new LocalDungeonPlanningIdentity(leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp)
                                : null;
                            foreach (var member in preScope.OnlineMembers)
                            {
                                if (member.Context.Session == context.Session)
                                    continue;
                                await EnterFollowerIntoManagedDungeonAsync(
                                    member.Context,
                                    runtime.Catalog.PreBakal.DungeonId,
                                    preScope.LeaderSlot,
                                    sharedIdentity,
                                    token,
                                    preScope);
                            }
                            if (!inheritedCleared.IsDefaultOrEmpty)
                                await SyncPreBakalClearedRoomsToPartyRunsAsync(preScope, inheritedCleared, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);
                            await BroadcastPreBakalPanelsAsync(preScope, context, packet.Sequence, runtime, token);
                        }
                        return enterResult;
                    }
                }
            }

            // 机械崛起：开战（100003219）已通过 C1645 自动回城后的滞后 C72，或军团本多人由队长带回准备房后的队员滞后 C72 幂等放行
            if (packet.Opcode == 72
                && !inManagedBefore
                && runtime.Catalog.IsLegionOrPreBakalChannel(channelBefore)
                && TryGetCharacter(context, out var postClearAccount, out var postClearChar))
            {
                var postScope = ResolvePartyScope(runtime, context, postClearAccount, postClearChar);
                if (channelBefore == runtime.Catalog.PreBakal.ChannelType)
                {
                    bool inRewardWindow;
                    lock (postScope.AuthoritativeState.SyncRoot)
                    {
                        inRewardWindow = postScope.AuthoritativeState.PreBakalState is PreBakalStateCleared or PreBakalStateReward;
                    }
                    if (inRewardWindow)
                    {
                        byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                        await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                        await BroadcastPreBakalPanelsAsync(postScope, context, packet.Sequence, runtime, token);
                        await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, runtime.GetOrCreateState(postClearAccount.Account, postClearChar.Id), runtime, token);
                        return new("Client110PreBakalPostReturnExitReplay");
                    }
                }
                else if (postScope.IsMultiMemberParty
                    && context.Session.Snapshot.Get<LocalTownRecovery>() is { } postRecovery
                    && postRecovery.Current(postClearAccount))
                {
                    byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                    await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, runtime.GetOrCreateState(postClearAccount.Account, postClearChar.Id), runtime, token);
                    return new("Client110LegionPostReturnExitReplay");
                }
            }

            // 机械崛起：开战副本内前置校验：超时失败结算、复活币上限校验（C41）、多人非队长禁止私自 C42 撤退
            uint? killedPreBakalMonsterCode = null;
            int preBakalDeadActorsBefore = 0;
            int preBakalClearedRoomsBefore = 0;
            if (inManagedBefore && dungeonBefore == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var preActAccount, out var preActChar))
            {
                var preActScope = ResolvePartyScope(runtime, context, preActAccount, preActChar);
                if (packet.Opcode is 37 or 39 or 40 or 41 or 45 or 117
                    && await TryHandlePreBakalTimeoutAsync(preActScope, context, packet.Sequence, runtime, token))
                {
                    return new("Client110PreBakalTimedOut");
                }

                if (packet.Opcode == 42 && !clearedBefore && preActScope.IsMultiMemberParty && !preActScope.IsSenderLeader)
                {
                    await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("机械崛起：开战中仅队长可带领队伍撤退。"), token);
                    return new("Client110PreBakalNonLeaderRetreatBlocked");
                }

                if (packet.Opcode == 41)
                {
                    bool coinExhausted;
                    lock (preActScope.AuthoritativeState.SyncRoot)
                    {
                        coinExhausted = preActScope.AuthoritativeState.PreBakalReviveCoinsUsed >= preActScope.AuthoritativeState.PreBakalReviveCoins;
                    }
                    if (coinExhausted)
                    {
                        await SendAckFrameAsync(context, 41, packet.Sequence, Client110DungeonPackets.ReviveRejected(), token);
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("机械崛起：开战全队复活币已耗尽，击杀隐藏目标可获得额外复活币。"), token);
                        return new("Client110PreBakalReviveCoinExhausted");
                    }
                }

                if (packet.Opcode == 39)
                {
                    try
                    {
                        var peekReport = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                        var peekRun = context.Session.Snapshot.Get<LocalDungeonState>();
                        if (peekRun?.Room is { } peekRoom)
                        {
                            preBakalDeadActorsBefore = peekRun.DeadActors.Count;
                            preBakalClearedRoomsBefore = peekRun.ClearedRooms.Count;
                            int actorBase = LocalDungeonNavigation.SceneActorBase(peekRun);
                            int monsterIdx = checked((int)peekReport.ActorKey) - actorBase;
                            if (monsterIdx >= 0 && monsterIdx < peekRoom.Monsters.Length)
                                killedPreBakalMonsterCode = peekRoom.Monsters[monsterIdx].Code;
                        }
                    }
                    catch (ProtocolException) { }
                }
            }

            // 多人军团/开战战斗与结算前置护航：
            // 1) 兼容未先发 C37 的简化测试或极端乱序（Loading 态收到 C39/C117 或跨坐标/切层 C45 自动推进 Loaded）；
            //    但对同坐标非切层 C45 重放（如幽暗岛二/三图 [arcade scroll move map] 卷轴滑屏 400~2250ms 期间每 50ms 重发 C45(1,0)）
            //    严禁提前推进 Loaded，否则重放 C45 会被拒为 ACK45[0,4,0]，且后续真正 C37 退化为 LoadReplay 漏发 N30 导致房间永久锁死！
            // 2) 多人同屏各自上报 C39 时，若该怪已被队友击杀并镜像进当前 DeadActors，直接幂等回空 N38，
            //    绝不转发给单人 CombatHandler 触发永久收据冲突与 ACK 39 (dl==0) 强行复活 Boss；
            // 3) 多人合击最后一击归属队友时，将 C39/C117 的 ReportedOwnerKey 归一化为当前会话角色以通过单人归属校验；
            // 4) 未单独上报 C39 的队友侧本地 DungeonCleared 仍可能为 false，护航 C46/C69/C70/C72。
            WirePacket dispatchPacket = packet;
            if (inManagedBefore && TryGetCharacter(context, out var activeAccount, out var activeCharacter))
            {
                if (packet.Opcode is 39 or 45 or 117
                    && context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading } loadingRun
                    && !IsSameRoomNonLayerMoveReplay(packet, loadingRun))
                {
                    try
                    {
                        await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    }
                    catch (NotSupportedException) { }
                }

                var activeScope = ResolvePartyScope(runtime, context, activeAccount, activeCharacter);
                // 对齐巴卡尔攻坚战：多人军团本/开战战斗中（未通关）严禁非队长私自 C42 或未结算 C72 [1,2,0] 撤退，防止撕裂队伍
                if (!clearedBefore && activeScope.IsMultiMemberParty && !activeScope.IsSenderLeader)
                {
                    if (packet.Opcode == 42)
                    {
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("组队挑战中仅队长可带领队伍撤退。"), token);
                        return new("Client110LegionNonLeaderRetreatBlocked");
                    }
                    if (packet.Opcode == 72 && packet.Body.Length >= 2 && packet.Body[0] == 1 && packet.Body[1] == 2)
                    {
                        bool partyAlreadySettled = false;
                        lock (activeScope.AuthoritativeState.SyncRoot)
                        {
                            var auth = activeScope.AuthoritativeState;
                            partyAlreadySettled = auth.ActivePartyRunToken != Guid.Empty && auth.LastSettledRunId == auth.ActivePartyRunToken;
                        }
                        if (!partyAlreadySettled)
                        {
                            await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.ExitRejected(packet.Body[1]), token);
                            await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                                LocalServerNoticePackets.Announcement("组队挑战中仅队长可带领队伍撤退。"), token);
                            return new("Client110LegionNonLeaderRetreatBlocked");
                        }
                    }
                }
                if (packet.Opcode == 39)
                {
                    if (context.DungeonDeaths is not null
                        && (dungeonBefore == runtime.Catalog.PreBakal.DungeonId || activeScope.OnlineMembers.Count > 1))
                    {
                        context = context with { DungeonDeaths = null };
                    }
                    LocalDungeonDeathReport? parsedReport = null;
                    try
                    {
                        parsedReport = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                    }
                    catch (ProtocolException) { }

                    if (parsedReport is { ActorKey: > 0 and <= ushort.MaxValue } report)
                    {
                        var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                        if (currentRun is not null && currentRun.DeadActors.Contains((ushort)report.ActorKey))
                        {
                            await SendNoticeFrameAsync(
                                Client110DungeonModule.WithBridgeFlag(context),
                                38,
                                packet.Sequence,
                                Client110DungeonPackets.DropsN38((ushort)report.ActorKey, [], activeCharacter.Id),
                                token);
                            await context.RecordResultAsync(
                                "Client110DungeonCombatPartyMirroredReplay",
                                $"actor={report.ActorKey}; run={currentRun.RunId}");

                            if (currentRun.DungeonCleared)
                            {
                                Guid settleKey;
                                bool shouldSettle;
                                var auth = activeScope.AuthoritativeState;
                                lock (auth.SyncRoot)
                                {
                                    settleKey = auth.ActivePartyRunToken != Guid.Empty ? auth.ActivePartyRunToken : currentRun.RunId;
                                    shouldSettle = settleKey == Guid.Empty || auth.LastSettledRunId != settleKey;
                                }
                                if (shouldSettle)
                                    await HandleManagedDungeonClearedAsync(context, packet.Sequence, dungeonBefore, currentRun, activeScope, settleKey, token);
                            }

                            return new("LocalDungeonCombatReplay", "PartyMirroredMonsterAlreadyDead");
                        }

                        if (activeScope.IsMultiMemberParty
                            && report.ReportedOwnerKey != activeCharacter.Id
                            && (report.ReportedOwnerKey == 0
                                || report.ReportedOwnerKey == ushort.MaxValue
                                || activeScope.OnlineMembers.Any(m => m.Character.Id == report.ReportedOwnerKey))
                            && packet.Body.Length >= 6)
                        {
                            byte[] patchedDeath = packet.Body.ToArray();
                            BinaryPrimitives.WriteUInt16LittleEndian(patchedDeath.AsSpan(4, 2), activeCharacter.Id);
                            dispatchPacket = packet with { Body = patchedDeath, Raw = patchedDeath };
                        }
                    }
                }
                else if (packet.Opcode == 41 && activeScope.IsMultiMemberParty)
                {
                    // 多人组队下若有同副本队友仍存活（或未全员满 10 秒团灭），迟到的 C41 绝不能走单人 LocalRevivalExecutor 的 goto default 把单人踢回城！
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (currentRun is { Phase: LocalDungeonPhase.Ready, Death: not null, DungeonCleared: false }
                        && LocalRevivalRules.Due(currentRun, nowTicks, System.Diagnostics.Stopwatch.Frequency))
                    {
                        bool anyPeerNotExpired = false;
                        foreach (var member in activeScope.OnlineMembers)
                        {
                            if (member.Context.Session == context.Session || !member.Context.Session.Snapshot.Active)
                                continue;
                            var peerRun = member.Context.Session.Snapshot.Get<LocalDungeonState>();
                            if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                                && peerRun.RunId == currentRun.RunId
                                && (peerRun.DungeonCleared || peerRun.Death is null
                                    || !LocalRevivalRules.Due(peerRun, nowTicks, System.Diagnostics.Stopwatch.Frequency)))
                            {
                                anyPeerNotExpired = true;
                                break;
                            }
                        }
                        if (anyPeerNotExpired)
                        {
                            await SendAckFrameAsync(context, 41, packet.Sequence, Client110DungeonPackets.ReviveRejected(), token);
                            await context.RecordResultAsync("Client110RevivalRejected",
                                $"run={currentRun.RunId}; cycle={currentRun.DeathCycle}; reason=PartyMemberRevivalWindowExpired");
                            return new("LocalRevivalRejected", "PartyMemberRevivalWindowExpired");
                        }
                    }
                }
                else if (packet.Opcode == 117 && activeScope.IsMultiMemberParty && packet.Body.Length == 39)
                {
                    ushort ownerKey = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(0, 2));
                    if (ownerKey != activeCharacter.Id
                        && (ownerKey is 0 or ushort.MaxValue || activeScope.OnlineMembers.Any(m => m.Character.Id == ownerKey)))
                    {
                        byte[] patchedConfirm = packet.Body.ToArray();
                        BinaryPrimitives.WriteUInt16LittleEndian(patchedConfirm.AsSpan(0, 2), activeCharacter.Id);
                        dispatchPacket = packet with { Body = patchedConfirm, Raw = patchedConfirm };
                    }
                }
            }

            if (inManagedBefore && !clearedBefore && packet.Opcode is 46 or 69 or 70 or 72
                && TryGetCharacter(context, out var settleAccount, out var settleCharacter))
            {
                var settleScope = ResolvePartyScope(runtime, context, settleAccount, settleCharacter);
                if (settleScope.IsMultiMemberParty)
                {
                    bool partySettled;
                    byte[]? cached2260 = null;
                    byte[]? cached2261 = null;
                    byte[]? cached2324 = null;
                    byte[]? cached2292 = null;
                    lock (settleScope.AuthoritativeState.SyncRoot)
                    {
                        var auth = settleScope.AuthoritativeState;
                        partySettled = auth.ActivePartyRunToken != Guid.Empty && auth.LastSettledRunId == auth.ActivePartyRunToken;
                        if (partySettled && auth.LastClearNoticeRunId == auth.ActivePartyRunToken)
                        {
                            cached2260 = auth.LastBasicRewardNotice;
                            cached2261 = auth.LastAdditionalRewardNotice;
                            cached2324 = auth.LastCloisterOperRewardNotice;
                            cached2292 = auth.LastPreBakalRewardNotice;
                        }
                    }

                    if (partySettled)
                    {
                        if (packet.Opcode == 46)
                        {
                            var actor = LocalEntryModule.View(settleCharacter);
                            await SendNoticeFrameAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(settleCharacter), token);
                            await SendNoticeFrameAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                            return new("Client110LegionPartyFollowerPlayResultSynced");
                        }
                        if (packet.Opcode == 69)
                        {
                            await SendAckFrameAsync(context, 69, packet.Sequence, LocalDungeonSettlementPackets.Scroll(), token);
                            return new("Client110LegionPartyFollowerScrollSynced");
                        }
                        if (packet.Opcode == 70)
                        {
                            await SendAckFrameAsync(context, 70, packet.Sequence,
                                LocalDungeonSettlementPackets.CardLayout(settleCharacter.Gameplay.Progression.Fatigue, 1), token);
                            if (cached2260 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, packet.Sequence, cached2260, token);
                            if (cached2261 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, packet.Sequence, cached2261, token);
                            if (cached2324 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, packet.Sequence, cached2324, token);
                            if (cached2292 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292, token);
                            return new("Client110LegionPartyFollowerLayoutSynced");
                        }
                        if (packet.Opcode == 72 && (packet.Body.Length < 2 || packet.Body[0] != 1 || packet.Body[1] != 2))
                        {
                            byte[] retreatBody = [1, 2, 0];
                            dispatchPacket = packet with { Body = retreatBody, Raw = retreatBody };
                        }
                    }
                }
            }

            if (packet.Opcode == 45 && dungeonBefore == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var moveAccount, out var moveCharacter))
            {
                try
                {
                    var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    if (!move.Layer)
                    {
                        var moveState = ResolvePartyScope(runtime, context, moveAccount, moveCharacter).AuthoritativeState;
                        lock (moveState.SyncRoot)
                            context = context with { Client110RoomMonsters = moveState.GetPreBakalRoomMonsters(move.X, move.Y) };
                    }
                }
                catch (ProtocolException) { }
            }

            RouteResult result;
            bool handledIndividualPartyMove = false;
            ReadOnlyMemory<byte> partyMoveRoomExtension = default;
            (byte X, byte Y)? partyMoveClearedSourceRoom = null;
            // 军团/开战副本已通关（如开战三龙击杀下发 N2292 后直接退图），若客户端未走普通地下城 C46 结算就发 C72 退出，
            // 仅在明确执行退出/撤退 (action == 1) 时直接走 LocalDungeonReturnCommand 回到特殊大厅，避免 action == 2 预选按钮误销毁活跃副本，
            // 同时避免单人结算执行器抛 "No current committed settlement result to exit"。
            bool directClearedReturn = packet.Opcode == 72
                && inManagedBefore
                && clearedBefore
                && packet.Body.Length >= 2
                && packet.Body[0] == 1
                && context.Session.Snapshot.Get<LocalDungeonSettlementState>() is not { ResultSent: true };
            if (packet.Opcode == 45
                && inManagedBefore
                && TryGetCharacter(context, out var movePartyAccount, out var movePartyCharacter)
                && ResolvePartyScope(runtime, context, movePartyAccount, movePartyCharacter) is { IsMultiMemberParty: true } movePartyScope)
            {
                var (moveResult, handledIndividual, moveExt, clearedSrc) = await TryHandleManagedPartyMoveRoomAsync(
                    movePartyScope, dispatchPacket, context, token);
                handledIndividualPartyMove = handledIndividual;
                partyMoveRoomExtension = moveExt;
                partyMoveClearedSourceRoom = clearedSrc;
                result = moveResult ?? await inner.HandleAsync(dispatchPacket, context, token);
            }
            else if (directClearedReturn)
            {
                LocalRevivalOutcome? returnOutcome = null;
                try
                {
                    var returnEffect = await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                    if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned } returned)
                        returnOutcome = returned;
                }
                catch (NotSupportedException)
                {
                    // 轻量测试夹具未注册 LocalRevivalExecutor 时安全回退至 inner。
                }

                if (returnOutcome?.Account.Selected is { } returnedChar)
                {
                    byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                    await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                    LocalCharacterView returnedActor;
                    if (dungeonBefore == runtime.Catalog.PreBakal.DungeonId)
                    {
                        // DNF.exe 0xe1a320 硬性要求开战通关回等待区 (161, 2) 才保留 0x229 奖励面板
                        returnedActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    }
                    else
                    {
                        returnedActor = LocalEntryModule.View(returnedChar);
                        if (context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobbyPos })
                        {
                            returnedActor = returnedActor with
                            {
                                Town = checked((byte)lobbyPos.Town),
                                Area = checked((byte)lobbyPos.Area),
                                X = lobbyPos.X,
                                Y = lobbyPos.Y,
                                Direction = lobbyPos.Direction,
                                AreaState = 0
                            };
                        }
                    }
                    await SendNoticeFrameAsync(context, LocalEntryPackets.AreaOpcode, packet.Sequence, Client110EntryPackets.Area(returnedActor), token);
                    await SendNoticeFrameAsync(context, LocalEntryPackets.TownOpcode, packet.Sequence, Client110EntryPackets.Town(returnedActor), token);
                    result = new("Client110LegionClearedDirectReturn");
                }
                else
                {
                    result = await inner.HandleAsync(dispatchPacket, context, token);
                }
            }
            else
            {
                result = await inner.HandleAsync(dispatchPacket, context, token);
            }

            int channelAfter = ResolveActiveChannelType(context);
            bool inManagedAfter = IsInManagedDungeon(context, runtime.Catalog, out uint dungeonAfter);
            bool relevantChannel = runtime.Catalog.IsLegionOrPreBakalChannel(channelBefore)
                || runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter);

            bool isPreBakalCountSyncOpcode = packet.Opcode is 4 or 120 or 143;
            bool isDuelChannel = context.Session.Snapshot.Get<LocalChannelState>()?.Kind
                is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;

            if (!relevantChannel && !inManagedBefore && !inManagedAfter && !requestedManaged)
            {
                if (isPreBakalCountSyncOpcode && !isDuelChannel
                    && TryGetCharacter(context, out var ordinaryAccount, out var ordinaryCharacter)
                    && ordinaryAccount.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
                {
                    var ordinaryState = runtime.GetOrCreateState(ordinaryAccount.Account, ordinaryCharacter.Id);
                    await SendPreBakalCountNoticesAsync(context, packet.Sequence, ordinaryState, runtime, token);
                }
                return result;
            }

            if (!TryGetCharacter(context, out var account, out var character))
                return result;

            var ownState = runtime.GetOrCreateState(account.Account, character.Id);
            var scope = ResolvePartyScope(runtime, context, account, character);
            var state = scope.AuthoritativeState;

            // 1. 选角/进大厅/切城镇（C4/C35/C36/C120/C143）：首次同步 N108 + N2262 + 专属频道状态，并在城镇/大厅投递挂起邮件奖励
            if (packet.Opcode is 4 or 35 or 36 or 120 or 143)
            {
                if (packet.Opcode == 4)
                    runtime.InvalidateChannelSync(context.Session.Id);

                bool pushedInitialSync = false;
                if (runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter)
                    && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                    && runtime.ShouldPushInitialChannelSync(context.Session.Id, character.Id, channelAfter))
                {
                    await SyncSpecialChannelAsync(context, packet.Sequence, channelAfter, scope, ownState, runtime, token);
                    pushedInitialSync = true;
                }

                // 除已随频道 83 首次同步发送外，其余军团/开战频道在 C4/C120/C143 均补发 N537(100003219)+N1434(raidType=8)，
                // 防止客户端切城初始化清空 g_DungeonMgr+0xfee8 或跨频道查看“切换频道 -> 机械崛起”时显示 0/3。
                if (isPreBakalCountSyncOpcode && !isDuelChannel
                    && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                    && !(pushedInitialSync && channelAfter == runtime.Catalog.PreBakal.ChannelType))
                {
                    await SendPreBakalCountNoticesAsync(context, packet.Sequence, ownState, runtime, token);
                }

                // 死亡倒计时等异步回城（C35）或建队后切入准备房间（C36 Area >= 2）：清理残留活跃副本 ID、重置已完结轮次、补推当前队伍面板，
                // 并在军团通关推进至下一关且回到准备区（C35）时，按成员幂等主动弹出下一关选牌窗（ACK 2046/2079/2142 action=1）。
                if (packet.Opcode is 35 or 36 && dungeonAfter == 0 && runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                {
                    bool inWaitingArea = context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position.Area: >= 2 };
                    bool needPanelPush = false;
                    ushort autoOperOpcode = 0;
                    byte[]? autoOperAckWire = null;
                    lock (state.SyncRoot)
                    {
                        // 开战通关回城后发 C35 时必须保留 state=5 供客户端弹出 0x229 奖励窗口；仅在玩家明确切区离开等待区（C36 Area<2）时重置回 0
                        bool preservePreBakalReward = packet.Opcode == 35
                            && (inWaitingArea || channelAfter == runtime.Catalog.PreBakal.ChannelType);
                        if (state.ResetFinishedLegionIfNeeded(channelAfter, runtime.Catalog, preservePreBakalReward, runtime.StrictGates))
                            needPanelPush = true;

                        if (packet.Opcode == 36 && !inWaitingArea && scope.IsSenderLeader
                            && channelAfter == runtime.Catalog.PreBakal.ChannelType
                            && state.PreBakalState == PreBakalStateStarting)
                        {
                            state.CancelPreBakalStartCountdownLocked();
                            state.PreBakalState = PreBakalStateIdle;
                            state.PreBakalSubState = 0;
                            needPanelPush = true;
                        }

                        if (packet.Opcode == 35)
                        {
                            if (channelAfter == runtime.Catalog.Ispins.ChannelType && state.IspinsActiveDungeonId != 0)
                            {
                                state.IspinsActiveDungeonId = 0;
                                needPanelPush = true;
                            }
                            else if (channelAfter == runtime.Catalog.DimensionCloister.ChannelType && state.CloisterActiveDungeonId != 0)
                            {
                                state.CloisterActiveDungeonId = 0;
                                needPanelPush = true;
                            }
                            else if (channelAfter == runtime.Catalog.DuskyIsland.ChannelType && state.DuskyActiveDungeonId != 0)
                            {
                                state.DuskyActiveDungeonId = 0;
                                needPanelPush = true;
                            }

                            if (TryConsumeNextPhaseOperPromptLocked(
                                state, channelAfter, context.Session.Id, runtime, out autoOperOpcode, out autoOperAckWire))
                            {
                                needPanelPush = true;
                            }
                        }
                    }

                    if (packet.Opcode == 36 && inWaitingArea)
                    {
                        needPanelPush = true;
                    }

                    if (needPanelPush && !pushedInitialSync)
                        await PushLegionChannelPanelsAsync(context, packet.Sequence, channelAfter, ownState, state, runtime, token);

                    if (autoOperAckWire is not null)
                        await SendAckFrameAsync(context, autoOperOpcode, sequence: 0, autoOperAckWire, token);
                }

                await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
                return result;
            }

            // 2. 选图/进图（C15/C16）：单人开战进 100003219 时确保状态就绪、同步 N2290+N2291，并继承撤退前已击杀三龙与已清迷宫房间
            if (packet.Opcode is 15 or 16)
            {
                uint targetId = dungeonAfter != 0 ? dungeonAfter : requestedDungeon ?? 0;
                if (targetId == runtime.Catalog.PreBakal.DungeonId)
                {
                    bool autoStarted = false;
                    ImmutableArray<(byte X, byte Y)> inheritedCleared = [];
                    lock (state.SyncRoot)
                    {
                        if (!runtime.StrictGates && state.PreBakalState != PreBakalStateInProgress)
                        {
                            state.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                            state.PreBakalState = PreBakalStateInProgress;
                            state.PreBakalSubState = 1;
                            state.PreBakalStartedAtUtc = runtime.Clock();
                            state.PreBakalRunCounter++;
                            state.ActivePartyRunToken = Guid.NewGuid();
                            autoStarted = true;
                        }
                        if (packet.Opcode == 16 && dungeonAfter == runtime.Catalog.PreBakal.DungeonId && state.PreBakalState == PreBakalStateInProgress)
                            inheritedCleared = state.GetPreBakalClearedRoomsSnapshot();
                    }

                    if (!inheritedCleared.IsDefaultOrEmpty)
                        await SyncPreBakalClearedRoomsToPartyRunsAsync(scope, inheritedCleared, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);

                    if (autoStarted || (packet.Opcode == 16 && dungeonAfter == runtime.Catalog.PreBakal.DungeonId))
                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }
                return result;
            }

            // 3. 副本加载完成（C37）：双向互推全队 N3 State 防多人互等卡门，并补推当前副本对应 HUD/面板态与 N1474 倒计时
            if (packet.Opcode == 37 && inManagedAfter)
            {
                if (scope.IsMultiMemberParty)
                    await SyncPartyMemberLoadedN3Async(scope, context, packet.Sequence, character, dungeonAfter, token);
                if (runtime.Catalog.Ispins.IsLegionDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2263(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.Ispins, runtime), token);
                }
                else if (runtime.Catalog.DimensionCloister.IsCloisterDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2322(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.DimensionCloister, runtime), token);
                }
                else if (runtime.Catalog.DuskyIsland.IsDuskyDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2468(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.DuskyIsland, runtime), token);
                }
                else if (dungeonAfter == runtime.Catalog.PreBakal.DungeonId)
                {
                    var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, packet.Sequence, info2290, token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, packet.Sequence, gauge2291, token);
                }
                return result;
            }

            // 4. 迷宫切房（C45）：[individual map movement] 副本已在 TryHandleManagedPartyMoveRoomAsync 按独立切房协议完成同步，绝不拉队友切房；
            //    非独立切房副本（机械崛起：开战 / 幽暗岛）仅在发起方成功切房后同步滞后队友并透传 18B RoomExtension 与旧房清房状态；
            //    同时推进机械崛起：开战 7×7 迷宫移动、暴龙王兵团游荡、龙交战状态与地域能量（0..3）并全队广播。
            if (packet.Opcode == 45 && inManagedAfter)
            {
                var runAfterMove = context.Session.Snapshot.Get<LocalDungeonState>();
                if (scope.IsMultiMemberParty
                    && !handledIndividualPartyMove
                    && runAfterMove?.Definition?.IndividualMapMovement != true
                    && result.Outcome == "LocalDungeonRoomStarted"
                    && runAfterMove is { Room: { } movedRoom })
                {
                    if (partyMoveRoomExtension.IsEmpty && packet.Body.Length >= Client110DungeonPackets.MoveRoomRequestBytes)
                        partyMoveRoomExtension = packet.Body.AsMemory(100, Client110DungeonPackets.RoomExtensionBytes);
                    await MirrorRoomMoveToPartyPeersAsync(
                        scope,
                        context,
                        dungeonAfter,
                        movedRoom.X,
                        movedRoom.Y,
                        token,
                        roomExtension: partyMoveRoomExtension,
                        clearedSourceRoom: partyMoveClearedSourceRoom);
                }

                if (dungeonAfter == runtime.Catalog.PreBakal.DungeonId
                    && result.Outcome == "LocalDungeonRoomStarted"
                    && packet.Body.Length >= 2)
                {
                    byte x = packet.Body[0];
                    byte y = packet.Body[1];
                    if (x < 7 && y < 7)
                    {
                        bool triggerAutoRevive = false;
                        ImmutableArray<(byte X, byte Y)> newlyClearedZoneRooms = [];
                        lock (state.SyncRoot)
                        {
                            if (runAfterMove is not null)
                                state.ApplyPreBakalKillProgress(runAfterMove, runtime.Catalog.PreBakal, killedMonsterCode: null, out _, out triggerAutoRevive, out newlyClearedZoneRooms);

                            state.AdvancePreBakalOnRoomMove(x, y, runtime.Catalog.PreBakal);
                        }

                        if (!newlyClearedZoneRooms.IsDefaultOrEmpty)
                            await SyncPreBakalClearedRoomsToPartyRunsAsync(scope, newlyClearedZoneRooms, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);
                        if (triggerAutoRevive)
                            await TriggerPreBakalAutoReviveDeadPeersAsync(scope, context, packet.Sequence, runtime, token);

                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                    }
                }
                return result;
            }

            // 5. 击杀与领主确认（C39 / C117）：镜像同步多人队友怪物死亡，同步开战龙女/兵团/隐藏目标/单龙击杀与 3×3 龙域清空 + 自动复活队友 + 检测通关广播结算面板
            if (packet.Opcode is 39 or 117)
            {
                var runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                uint activeDungeon = dungeonAfter != 0 ? dungeonAfter : dungeonBefore;
                if (packet.Opcode == 39)
                    await MirrorMonsterDeathToPartyPeersAsync(scope, packet, context, activeDungeon, runAfter, result, token);
                if (runAfter is not null && activeDungeon == runtime.Catalog.PreBakal.DungeonId)
                {
                    bool boardUpdated;
                    int newlyKilledDragons;
                    bool triggerAutoRevive;
                    bool allDragonsNowKilled;
                    ImmutableArray<(byte X, byte Y)> newlyClearedZoneRooms;
                    bool verifiedKill = packet.Opcode == 39
                        && (runAfter.DeadActors.Count > preBakalDeadActorsBefore
                            || runAfter.ClearedRooms.Count > preBakalClearedRoomsBefore);
                    lock (state.SyncRoot)
                    {
                        boardUpdated = state.ApplyPreBakalKillProgress(
                            runAfter,
                            runtime.Catalog.PreBakal,
                            verifiedKill ? killedPreBakalMonsterCode : null,
                            out newlyKilledDragons,
                            out triggerAutoRevive,
                            out newlyClearedZoneRooms);

                        if (newlyKilledDragons > 0)
                        {
                            foreach (var member in scope.OnlineMembers)
                            {
                                var memberRun = member.Context.Session.Snapshot.Get<LocalDungeonState>();
                                if (memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var mDgn }
                                    && mDgn == runtime.Catalog.PreBakal.DungeonId)
                                {
                                    string mKey = BuildPreBakalMemberKey(member.Account, member.Character);
                                    state.PreBakalMemberDragonKills[mKey] = state.PreBakalMemberDragonKills.GetValueOrDefault(mKey) + newlyKilledDragons;
                                }
                            }
                        }

                        allDragonsNowKilled = state.AreAllPreBakalDragonsKilled();
                    }

                    if (!newlyClearedZoneRooms.IsDefaultOrEmpty || (allDragonsNowKilled && !runAfter.DungeonCleared))
                    {
                        await SyncPreBakalClearedRoomsToPartyRunsAsync(
                            scope,
                            newlyClearedZoneRooms,
                            markDungeonCleared: allDragonsNowKilled,
                            runtime.Catalog.PreBakal.DungeonId,
                            token);
                        runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                    }

                    if (triggerAutoRevive)
                        await TriggerPreBakalAutoReviveDeadPeersAsync(scope, context, packet.Sequence, runtime, token);

                    if (boardUpdated && runAfter is not { DungeonCleared: true })
                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }
                if (runAfter is { DungeonCleared: true })
                {
                    Guid settleKey;
                    bool shouldSettle;
                    lock (state.SyncRoot)
                    {
                        settleKey = state.ActivePartyRunToken != Guid.Empty ? state.ActivePartyRunToken : runAfter.RunId;
                        shouldSettle = !clearedBefore || settleKey == Guid.Empty || state.LastSettledRunId != settleKey;
                    }
                    if (shouldSettle)
                        await HandleManagedDungeonClearedAsync(context, packet.Sequence, activeDungeon, runAfter, scope, settleKey, token);
                }
                return result;
            }

            // 5a. 副本玩家阵亡/复活币复活（C40/C41）：机械崛起：开战扣减全队复活币并刷新 N2290；多人副本广播 N32 同步头像与存活态
            if (packet.Opcode is 40 or 41)
            {
                if (packet.Opcode == 41
                    && (dungeonAfter == runtime.Catalog.PreBakal.DungeonId || dungeonBefore == runtime.Catalog.PreBakal.DungeonId)
                    && string.Equals(result.Outcome, "LocalRevivalRevived", StringComparison.Ordinal))
                {
                    lock (state.SyncRoot)
                    {
                        if (state.PreBakalReviveCoinsUsed < state.PreBakalReviveCoins)
                            state.PreBakalReviveCoinsUsed++;
                    }
                    await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }

                if (scope.IsMultiMemberParty)
                {
                    if (packet.Opcode == 40 && string.Equals(result.Outcome, "LocalRevivalDead", StringComparison.Ordinal))
                        BroadcastLifeStateToPartyPeers(scope, context, LocalRevivalPackets.State(character.Id, alive: false));
                    else if (packet.Opcode == 41 && string.Equals(result.Outcome, "LocalRevivalRevived", StringComparison.Ordinal))
                        BroadcastLifeStateToPartyPeers(scope, context, LocalRevivalPackets.State(character.Id, alive: true));
                }
                return result;
            }

            // 5b. 结算上报（C46 / C70 PlayResult）：军团/开战本已抑制普通 N34/N35 翻牌，在此及时补推专属奖励面板（N2260/N2261/N2324/N2292）
            if (packet.Opcode is 46 or 70
                && !string.Equals(result.Outcome, "LocalDungeonSettlementResultReplay", StringComparison.Ordinal))
            {
                var runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                uint activeDungeon = dungeonAfter != 0 ? dungeonAfter : dungeonBefore;
                if (runtime.Catalog.Ispins.IsLegionDungeon(activeDungeon)
                    || runtime.Catalog.DimensionCloister.IsCloisterDungeon(activeDungeon)
                    || runtime.Catalog.DuskyIsland.IsDuskyDungeon(activeDungeon)
                    || activeDungeon == runtime.Catalog.PreBakal.DungeonId)
                {
                    Guid settleKey;
                    byte[]? cached2260 = null;
                    byte[]? cached2261 = null;
                    byte[]? cached2324 = null;
                    byte[]? cached2292 = null;
                    bool needSettle = false;
                    bool advancedPreBakalToReward = false;
                    lock (state.SyncRoot)
                    {
                        settleKey = state.ActivePartyRunToken != Guid.Empty ? state.ActivePartyRunToken : (runAfter?.RunId ?? Guid.Empty);
                        bool alreadySettled = settleKey != Guid.Empty && state.LastSettledRunId == settleKey;
                        if (!alreadySettled && runAfter is { DungeonCleared: true })
                        {
                            needSettle = true;
                        }
                        else if (state.LastClearNoticeRunId == settleKey && settleKey != Guid.Empty)
                        {
                            cached2260 = state.LastBasicRewardNotice;
                            cached2261 = state.LastAdditionalRewardNotice;
                            cached2324 = state.LastCloisterOperRewardNotice;
                            cached2292 = state.LastPreBakalRewardNotice;
                        }
                        if (packet.Opcode == 70
                            && activeDungeon == runtime.Catalog.PreBakal.DungeonId
                            && state.PreBakalState == PreBakalStateCleared)
                        {
                            state.PreBakalState = PreBakalStateReward;
                            state.PreBakalSubState = PreBakalSubStateVictory;
                            advancedPreBakalToReward = true;
                        }
                    }

                    if (needSettle && runAfter is not null)
                    {
                        await HandleManagedDungeonClearedAsync(context, packet.Sequence, activeDungeon, runAfter, scope, settleKey, token);
                    }
                    else
                    {
                        if (cached2260 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, packet.Sequence, cached2260, token);
                        if (cached2261 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, packet.Sequence, cached2261, token);
                        if (cached2324 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, packet.Sequence, cached2324, token);
                        if (cached2292 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292, token);
                        if (advancedPreBakalToReward)
                            await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                    }
                }
                return result;
            }

            // 6. 结算退图（C72）或中途撤退回城（C42/未通关C72）：
            //    - 开战已通关后不论发 C42 还是 C72 均保留/推进至 state=5 (PreBakalStateReward) 并补发 N2292 + 等待区 (161,2) 以弹出 0x229 结算翻牌窗；
            //    - 开战未通关中途撤退：保留已杀三龙/迷宫进度，按 PVF [retry dungeon time] 30/60/90/120/180s 施加递增再入场冷却！
            if (packet.Opcode is 42 or 72)
            {
                bool isPreBakalExit = channelAfter == runtime.Catalog.PreBakal.ChannelType
                    || dungeonBefore == runtime.Catalog.PreBakal.DungeonId;
                bool preBakalClearedOrReward;
                lock (state.SyncRoot)
                {
                    preBakalClearedOrReward = isPreBakalExit
                        && (clearedBefore || state.PreBakalState is PreBakalStateCleared or PreBakalStateReward);
                }

                bool retreatedIncomplete = (packet.Opcode == 42 || (packet.Opcode == 72 && !clearedBefore))
                    && !preBakalClearedOrReward;
                bool finishedReset = false;
                bool preBakalCooldownApplied = false;
                byte[]? cached2292ForRewardExit = null;
                lock (state.SyncRoot)
                {
                    if (retreatedIncomplete)
                    {
                        if (channelAfter == runtime.Catalog.Ispins.ChannelType)
                            state.IspinsActiveDungeonId = 0;
                        else if (channelAfter == runtime.Catalog.DimensionCloister.ChannelType)
                            state.CloisterActiveDungeonId = 0;
                        else if (channelAfter == runtime.Catalog.DuskyIsland.ChannelType)
                            state.DuskyActiveDungeonId = 0;
                        else if (isPreBakalExit && dungeonBefore == runtime.Catalog.PreBakal.DungeonId && dungeonAfter == 0
                            && state.PreBakalState == PreBakalStateInProgress)
                        {
                            state.PreBakalRetreatCount++;
                            int cdIdx = Math.Clamp(state.PreBakalRetreatCount - 1, 0, PreBakalRetryCooldownSeconds.Length - 1);
                            uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
                            state.PreBakalReenterCooldownEndUnix = nowUnix + PreBakalRetryCooldownSeconds[cdIdx];
                            preBakalCooldownApplied = true;
                        }
                    }

                    if (dungeonAfter == 0 && runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                    {
                        bool preservePreBakalReward = preBakalClearedOrReward;
                        finishedReset = state.ResetFinishedLegionIfNeeded(channelAfter, runtime.Catalog, preservePreBakalReward, runtime.StrictGates);
                        if (preservePreBakalReward && state.PreBakalSubState != PreBakalSubStateFailure)
                            cached2292ForRewardExit = state.LastPreBakalRewardNotice;
                    }
                }

                if (dungeonBefore != 0 && dungeonAfter == 0 && scope.IsMultiMemberParty && scope.IsSenderLeader)
                {
                    await MirrorExitToPartyPeersAsync(
                        scope,
                        context,
                        dungeonBefore,
                        channelAfter,
                        runtime,
                        token,
                        preBakalClearedOrReward: preBakalClearedOrReward,
                        preBakalRewardNotice: cached2292ForRewardExit);
                }

                // 若玩家通关后通过 C42 手动返回且落点不在等待区 (161, 2)，主动修正落点至 (161, 2) 并确保已下发 N2292 再推 N2290(state=5)
                if (preBakalClearedOrReward && dungeonBefore == runtime.Catalog.PreBakal.DungeonId && dungeonAfter == 0)
                {
                    if (cached2292ForRewardExit is not null)
                        await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292ForRewardExit, token);
                    if (packet.Opcode == 42)
                    {
                        var waitingActor = BuildPreBakalWaitingAreaActor(character);
                        await SendNoticeFrameAsync(context, LocalEntryPackets.AreaOpcode, packet.Sequence, Client110EntryPackets.Area(waitingActor), token);
                        await SendNoticeFrameAsync(context, LocalEntryPackets.TownOpcode, packet.Sequence, Client110EntryPackets.Town(waitingActor), token);
                    }
                }

                if (runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                {
                    if (finishedReset || preBakalCooldownApplied)
                    {
                        if (channelAfter == runtime.Catalog.PreBakal.ChannelType)
                            await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
                        else
                            await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, channelAfter, runtime, token, onlyInLobby: true);
                    }
                    else
                    {
                        await PushLegionChannelPanelsAsync(context, packet.Sequence, channelAfter, ownState, state, runtime, token);
                    }
                }

                await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
            }

            return result;
        }

        private static async ValueTask PushLegionChannelPanelsAsync(
            RouteContext context,
            ushort sequence,
            int channelType,
            CharacterContentState ownState,
            CharacterContentState progressState,
            RuntimeState runtime,
            CancellationToken token)
        {
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                sequence, BuildNotice2262(ownState, runtime.Catalog, runtime.StrictGates, progressState), token);

            if (channelType == runtime.Catalog.Ispins.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, sequence, BuildNotice2263(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, sequence, BuildNotice2322(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, sequence, BuildNotice2468(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.PreBakal.ChannelType)
            {
                var (info2290, gauge2291) = BuildPreBakalNotices(progressState, runtime);
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
            }
        }

        private async ValueTask HandleManagedDungeonClearedAsync(
            RouteContext context,
            ushort sequence,
            uint dungeonId,
            LocalDungeonState run,
            LegionPartyScope scope,
            Guid settleKey,
            CancellationToken token)
        {
            var state = scope.AuthoritativeState;
            ulong clearMs = run.ClearElapsedMilliseconds > 0 ? run.ClearElapsedMilliseconds : 60_000ul;

            if (runtime.Catalog.Ispins.IsLegionDungeon(dungeonId))
            {
                Client110IspinsOperationTier tier;
                int clearedPhase;
                bool allFourCleared;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = runtime.Catalog.Ispins.TryGetDragonByDungeon(dungeonId, out var dragon)
                        ? dragon.DragonIndex
                        : Math.Clamp(state.IspinsPhaseIndex, 0, 3);

                    tier = runtime.Catalog.Ispins.TryGetOperationTier(state.IspinsSelectedOper, out var found)
                        ? found
                        : runtime.Catalog.Ispins.OperationTiers[0];
                    state.IspinsDragonStates[clearedPhase] = 2;
                    state.IspinsPhaseRewardUsed[clearedPhase] = 1;
                    allFourCleared = state.IspinsDragonStates.All(s => s >= 2);
                    if (allFourCleared)
                    {
                        state.IspinsState = LegionContentStateFinished;
                        state.IspinsSubState = 0;
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.IspinsPhaseIndex = Math.Min(3, clearedPhase + 1);
                        state.IspinsDragonStates[state.IspinsPhaseIndex] = 1;
                        state.IspinsSelectedOper = -1;
                        state.IspinsSelectedCardId = -1;
                        state.IspinsState = LegionContentStateWaitOperSelect;
                        state.IspinsOperPromptArmed = true;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        state.RollIspinsOperCards();
                    }

                    runSeq = ++state.IspinsRunCounter;
                    weekKey = state.WeekKey;
                }

                // 严格对齐 PVF stolenlandispins.etc + legionsystem.etc (10332470 / 10334098 / 10334659 / 10332483)：
                // 1阶: 分裂龙息60(40+20) + 金绿25 + 炉岩核100；2阶: 分裂54(34+20) + 融合6 + 金绿37 + 炉岩核100；3阶: 分裂48(28+20) + 融合12 + 金绿50 + 炉岩核100
                // 装备(原版×3): 1/2阶 0史诗 + 3.75%(1.25%×3)贴膜；3阶 60%(20%×3)定制史诗 + 3.75%贴膜；全通仅勇者光迹，无保底贴膜
                uint splitBreathCount = tier.TierIndex switch { >= 2 => 48u, 1 => 54u, _ => 60u };
                uint fusedBreathCount = tier.TierIndex switch { >= 2 => 12u, 1 => 6u, _ => 0u };
                uint berylCount = tier.TierIndex switch { >= 2 => 50u, 1 => 37u, _ => 25u };
                int bonusCustomChance = tier.TierIndex >= 2 ? 6_000 : 0;
                string ispinsRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var additionalLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"ispins:{weekKey}:{clearedPhase}:{runSeq}:{ispinsRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                        runtime.Catalog.EquipmentRewards,
                        runtime.Catalog.EquipmentRewards.IspinsFusions,
                        memberSeed,
                        guaranteedEpics: 0,
                        bonusCustomChancePer10000: bonusCustomChance,
                        fusionChancePer10000: 375,
                        includeGuaranteedFusion: false);

                    var memberBasic = new List<Client110LegionRewardItem>();
                    var memberAdditional = new List<Client110LegionRewardItem>();
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();

                    void AddBasic(uint id, uint cnt)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberBasic.Add(new(id, cnt));
                    }
                    void AddAdditional(uint id, uint cnt, ushort goldFlag = 0)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberAdditional.Add(new(id, cnt, Field0C: goldFlag));
                    }

                    // 基础材料写入 N2260 独立槽位 {0,1,6,10}（最多 4 项，避免踩入 {2..5,7..9} 合并槽被覆盖）
                    AddBasic(ItemIspinsSplitBreath, splitBreathCount);
                    if (fusedBreathCount > 0) AddBasic(ItemIspinsFusedBreath, fusedBreathCount);
                    AddBasic(ItemBeryl, berylCount);
                    AddBasic(ItemFlawlessCore, 100u);

                    // 勇者光迹一关一个（全通 4 龙共 4 个）+ 定制史诗/融合贴膜放入 N2261 独立槽位并触发金牌(Field0C=1)
                    AddAdditional(runtime.Catalog.Ispins.TotalRewardItemId, 1u);
                    bool gotGoldItem = false;
                    foreach (uint equipId in basicEquips)
                    {
                        AddAdditional(equipId, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    foreach (uint equipId in additionalEquips)
                    {
                        AddAdditional(equipId, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    goldCardFlags[slot] = gotGoldItem;

                    basicLists[slot] = memberBasic;
                    additionalLists[slot] = memberAdditional;

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.IspinsPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"ispins:{weekKey}:{clearedPhase}:{ispinsRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "ispins",
                            MailSender: "失落之地：伊斯大陆",
                            MailTitle: "伊斯大陆作战通关奖励",
                            MailBody: $"已完成伊斯大陆阶段 {clearedPhase + 1} 作战，请查收通关奖励。",
                            Items: grantItems.ToImmutable()));
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    additionalLists,
                    extraHasSeparatorHeader: true,
                    goldCardFlags,
                    out var basicMatrix,
                    out var additionalMatrix,
                    out bool anyAdditional);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2261 = Client110LegionPreBakalPackets.Notice2261(anyAdditional, additionalMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = n2261;
                    state.LastCloisterOperRewardNotice = null;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, n2261)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.Ispins.ChannelType, runtime, token);
                if (allFourCleared)
                    await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.Ispins.RewardDungeonId, settleKey, 40, token);
                await context.RecordResultAsync("Client110IspinsCleared", $"dungeon={dungeonId}; phase={clearedPhase}; allCleared={allFourCleared}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (runtime.Catalog.DimensionCloister.IsCloisterDungeon(dungeonId))
            {
                Client110CloisterOperationTier tier;
                int clearedPhase;
                bool allThreeCleared;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                    if (runtime.Catalog.DimensionCloister.TryGetBossByDungeon(dungeonId, out var boss))
                    {
                        state.CloisterBossStates[boss.BossIndex] = 2;
                        for (int i = 0; i < 3; i++)
                        {
                            if (state.CloisterWeeklyBossOrder[i] == boss.BossIndex)
                            {
                                clearedPhase = i;
                                break;
                            }
                        }
                    }
                    else
                    {
                        short fallbackBoss = state.CloisterWeeklyBossOrder[clearedPhase];
                        if (fallbackBoss is < 0 or >= 5)
                            fallbackBoss = (short)clearedPhase;
                        state.CloisterBossStates[fallbackBoss] = 2;
                    }

                    tier = runtime.Catalog.DimensionCloister.TryGetOperationTier(state.CloisterSelectedOper, out var found)
                        ? found
                        : runtime.Catalog.DimensionCloister.OperationTiers[0];
                    state.CloisterPhaseRewardUsed[clearedPhase] = 1;
                    allThreeCleared = state.AreAllCloisterBossesCleared();
                    if (allThreeCleared)
                    {
                        state.CloisterState = LegionContentStateFinished;
                        state.CloisterSubState = 0;
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.CloisterPhaseIndex = Math.Min(2, clearedPhase + 1);
                        short nextBoss = state.CloisterWeeklyBossOrder[state.CloisterPhaseIndex];
                        if (nextBoss is >= 0 and < 5)
                            state.CloisterBossStates[nextBoss] = 1;
                        state.CloisterSelectedOper = -1;
                        state.CloisterSelectedCardId = -1;
                        state.CloisterState = LegionContentStateWaitOperSelect;
                        state.CloisterOperPromptArmed = true;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        state.RollCloisterOperCards();
                    }

                    runSeq = ++state.CloisterRunCounter;
                    weekKey = state.WeekKey;
                }

                // 严格对齐 PVF myresdimensioncloister.etc + legionsystem.etc (10338472 / 10338477..10338493)
                uint hazyCount = tier.TierIndex switch { >= 2 => 48u, 1 => 54u, _ => 60u };
                uint radiantCount = tier.TierIndex switch { >= 2 => 12u, 1 => 6u, _ => 0u };
                uint berylCount = tier.TierIndex switch { >= 3 => 116u, 2 => 67u, 1 => 50u, _ => 33u };
                int bonusCustomChance = tier.TierIndex >= 2 ? 6_000 : 0;
                string cloisterRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var operLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"cloister:{weekKey}:{clearedPhase}:{runSeq}:{cloisterRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                        runtime.Catalog.EquipmentRewards,
                        runtime.Catalog.EquipmentRewards.CloisterFusions,
                        memberSeed,
                        guaranteedEpics: 0,
                        bonusCustomChancePer10000: bonusCustomChance,
                        fusionChancePer10000: 500,
                        includeGuaranteedFusion: false);

                    var memberBasic = new List<Client110LegionRewardItem>();
                    var memberOper = new List<Client110LegionRewardItem>();
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();

                    void AddBasic(uint id, uint cnt)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberBasic.Add(new(id, cnt));
                    }
                    void AddOper(uint id, uint cnt, ushort goldFlag = 0)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberOper.Add(new(id, cnt, Field0C: goldFlag));
                    }

                    // 基础材料写入 N2260 独立槽位 {0,1,6,10}（最多 4 项）；勇者光迹(一关一个)与高价值装备/晶体/贴膜写入 N2324
                    AddBasic(ItemCloisterHazyFragment, hazyCount);
                    if (radiantCount > 0)
                        AddBasic(ItemCloisterRadiantFragment, radiantCount);
                    AddBasic(ItemBeryl, berylCount);
                    AddBasic(ItemFlawlessCore, 200u);

                    AddOper(ItemCloisterValorTrace, 1u);
                    bool gotGoldItem = false;
                    if (tier.IsTranscendence && DeterministicDraw($"{memberSeed}:cube", 0, 10_000u) < 7_500u)
                    {
                        AddOper(ItemWarpedCube, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    foreach (uint equipId in basicEquips)
                    {
                        AddOper(equipId, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    foreach (uint equipId in additionalEquips)
                    {
                        AddOper(equipId, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    goldCardFlags[slot] = gotGoldItem;

                    basicLists[slot] = memberBasic;
                    operLists[slot] = memberOper;

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.CloisterPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"cloister:{weekKey}:{clearedPhase}:{cloisterRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "dimension_cloister",
                            MailSender: "大魔法师的次元回廊",
                            MailTitle: tier.IsTranscendence ? "次元回廊超越难度通关奖励" : "次元回廊通关奖励",
                            MailBody: $"已完成大魔法师的次元回廊阶段 {clearedPhase + 1}（{tier.Name}），请查收奖励。",
                            Items: grantItems.ToImmutable()));
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    operLists,
                    extraHasSeparatorHeader: false,
                    goldCardFlags,
                    out var basicMatrix,
                    out var operMatrix,
                    out bool anyOper);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2324 = Client110LegionPreBakalPackets.Notice2324(anyOper, operMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = null;
                    state.LastCloisterOperRewardNotice = n2324;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, n2324)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.DimensionCloister.ChannelType, runtime, token);
                if (allThreeCleared)
                    await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.DimensionCloister.RewardDungeonId, settleKey, 40, token);
                await context.RecordResultAsync("Client110CloisterCleared", $"dungeon={dungeonId}; phase={clearedPhase}; tier={tier.Code}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (runtime.Catalog.DuskyIsland.IsDuskyDungeon(dungeonId))
            {
                Client110DuskyOperationTier tier;
                int clearedPhase;
                bool allThreeCleared;
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    clearedPhase = runtime.Catalog.DuskyIsland.TryGetBossByDungeon(dungeonId, out var boss)
                        ? boss.BossIndex
                        : Math.Clamp(state.DuskyPhaseIndex, 0, 2);

                    tier = runtime.Catalog.DuskyIsland.TryGetOperationTier(state.DuskySelectedOper, out var found)
                        ? found
                        : runtime.Catalog.DuskyIsland.OperationTiers[0];
                    state.DuskyBossStates[clearedPhase] = 2;
                    state.DuskyPhaseRewardUsed[clearedPhase] = 1;
                    allThreeCleared = state.DuskyBossStates.All(s => s >= 2);
                    if (allThreeCleared)
                    {
                        state.DuskyState = LegionContentStateFinished;
                        state.DuskySubState = 0;
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                    }
                    else
                    {
                        state.DuskyPhaseIndex = Math.Min(2, clearedPhase + 1);
                        state.DuskyBossStates[state.DuskyPhaseIndex] = 1;
                        state.DuskyStageSelectedCards[state.DuskyPhaseIndex] = default;
                        state.DuskySelectedOper = -1;
                        state.DuskySelectedCardId = -1;
                        state.DuskyState = LegionContentStateWaitOperSelect;
                        state.DuskyOperPromptArmed = true;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        state.RollDuskyOperCards(state.DuskyPhaseIndex);
                    }

                    runSeq = ++state.DuskyRunCounter;
                    weekKey = state.WeekKey;
                }

                uint settledAura = tier.TierIndex switch { >= 3 => 29u, 2 => 35u, 1 => 37u, _ => 39u };
                uint floatingAura = tier.TierIndex switch { >= 3 => 10u, 2 => 4u, 1 => 2u, _ => 0u };
                uint berylCount = tier.TierIndex switch { >= 3 => 266u, 2 => 167u, 1 => 150u, _ => 134u };
                uint coreCount = tier.TierIndex switch { >= 3 => 366u, 2 => 267u, 1 => 250u, _ => 234u };
                int guaranteedEpics = tier.IsLiberation ? 2 : 1;
                int bonusCustomChance = tier.TierIndex switch { >= 3 => 0, 2 => 10_000, 1 => 6_000, _ => 0 };
                int fusionChance = tier.TierIndex switch { >= 3 => 0, 2 => 1_500, 1 => 300, _ => 0 };
                string duskyRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();

                var basicLists = new List<Client110LegionRewardItem>?[4];
                var additionalLists = new List<Client110LegionRewardItem>?[4];
                byte[] noRewardFlags = [1, 1, 1, 1];
                bool[] goldCardFlags = new bool[4];

                foreach (var member in scope.OnlineMembers)
                {
                    int slot = Math.Clamp((int)member.Slot, 0, 3);
                    noRewardFlags[slot] = 0;

                    string memberSeed = $"dusky:{weekKey}:{clearedPhase}:{runSeq}:{duskyRunToken}:{member.Account.Account}:{member.Character.Id}";
                    var (basicEquips, additionalEquips) = RollLegionStageEquipments(
                        runtime.Catalog.EquipmentRewards,
                        runtime.Catalog.EquipmentRewards.DuskyFusions,
                        memberSeed,
                        guaranteedEpics: guaranteedEpics,
                        bonusCustomChancePer10000: bonusCustomChance,
                        fusionChancePer10000: fusionChance,
                        customSharePer10000: tier.IsLiberation ? 6_000 : 3_000,
                        forceFirstCustomEpic: tier.IsLiberation,
                        includeGuaranteedFusion: tier.IsLiberation);

                    var memberBasic = new List<Client110LegionRewardItem>();
                    var memberAdditional = new List<Client110LegionRewardItem>();
                    var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();

                    void AddBasic(uint id, uint cnt)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberBasic.Add(new(id, cnt));
                    }
                    void AddAdditional(uint id, uint cnt, ushort goldFlag = 0)
                    {
                        if (id == 0 || cnt == 0) return;
                        grantItems.Add((id, cnt));
                        memberAdditional.Add(new(id, cnt, Field0C: goldFlag));
                    }

                    // 基础材料写入 N2260 独立槽位 {0,1,6,10}（按核心材料优先排序，若溢出则低价值材料让位给装备/贴膜/光迹，邮件仍 100% 全额发放）
                    AddBasic(ItemDuskySettledAura, settledAura);
                    if (floatingAura > 0) AddBasic(ItemDuskyFloatingAura, floatingAura);
                    AddBasic(ItemBeryl, berylCount);
                    AddBasic(ItemFlawlessCore, coreCount);
                    AddBasic(ItemDimFloatingStone, 10u);

                    // 勇者光迹一关一个（全通 3 关共 3 个）+ 装备/定制/贴膜/制胜者奖章放入 N2261 独立槽位
                    AddAdditional(runtime.Catalog.DuskyIsland.TotalRewardItemId, 1u);
                    bool gotGoldItem = false;
                    if (allThreeCleared && tier.IsLiberation)
                    {
                        AddAdditional(ItemDuskyVictorMedal, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    foreach (uint equipId in basicEquips)
                    {
                        bool isHighValue = runtime.Catalog.EquipmentRewards.CustomEpics.Contains(equipId)
                            || runtime.Catalog.EquipmentRewards.DuskyFusions.Contains(equipId)
                            || tier.IsLiberation;
                        AddAdditional(equipId, 1u, goldFlag: isHighValue ? (ushort)1 : (ushort)0);
                        if (isHighValue)
                            gotGoldItem = true;
                    }
                    foreach (uint equipId in additionalEquips)
                    {
                        AddAdditional(equipId, 1u, goldFlag: 1);
                        gotGoldItem = true;
                    }
                    goldCardFlags[slot] = gotGoldItem;

                    basicLists[slot] = memberBasic;
                    additionalLists[slot] = memberAdditional;

                    lock (member.OwnState.SyncRoot)
                    {
                        member.OwnState.DuskyPhaseRewardUsed[clearedPhase] = 1;
                        member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                            DeliveryKey: $"dusky:{weekKey}:{clearedPhase}:{duskyRunToken}:{member.Account.Account}:{member.Character.Id}",
                            ContentCode: "dusky_island",
                            MailSender: "幽暗岛",
                            MailTitle: tier.IsLiberation ? "幽暗岛因果毁灭通关奖励" : "幽暗岛作战通关奖励",
                            MailBody: $"已完成幽暗岛阶段 {clearedPhase + 1}（{tier.Name}），请查收奖励。",
                            Items: grantItems.ToImmutable()));
                    }
                }

                FinalizeLegionPopupMatrices(
                    basicLists,
                    additionalLists,
                    extraHasSeparatorHeader: true,
                    goldCardFlags,
                    out var basicMatrix,
                    out var additionalMatrix,
                    out bool anyAdditional);

                byte[] n2260 = Client110LegionPreBakalPackets.Notice2260(basicMatrix, clearMs, noRewardFlags);
                byte[] n2261 = Client110LegionPreBakalPackets.Notice2261(anyAdditional, additionalMatrix, noRewardFlags);
                lock (state.SyncRoot)
                {
                    state.LastClearNoticeRunId = settleKey;
                    state.LastBasicRewardNotice = n2260;
                    state.LastAdditionalRewardNotice = n2261;
                    state.LastCloisterOperRewardNotice = null;
                }

                await BroadcastNoticesToPartyAsync(scope, context, sequence,
                [
                    (Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, n2260),
                    (Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, n2261)
                ], token);
                await BroadcastLegionPanelsAsync(scope, context, sequence, runtime.Catalog.DuskyIsland.ChannelType, runtime, token);
                if (allThreeCleared)
                    await CreditDumplingPartyAsync(scope, settleKey, 40, token);
                await context.RecordResultAsync("Client110DuskyCleared", $"dungeon={dungeonId}; phase={clearedPhase}; allCleared={allThreeCleared}; tier={tier.Code}; members={scope.OnlineMembers.Count}");
                return;
            }

            if (dungeonId == runtime.Catalog.PreBakal.DungeonId)
            {
                bool grantClearReward = false;
                uint clearSec = (uint)Math.Max(1ul, clearMs / 1000ul);
                uint runSeq;
                long weekKey;

                lock (state.SyncRoot)
                {
                    if (state.LastSettledRunId == settleKey && settleKey != Guid.Empty)
                        return;
                    state.LastSettledRunId = settleKey;

                    // 标记三龙全部击杀并清除三龙域（byte[0]=1），地域能量归零，进入胜利演出态 (state=3, subState=1)
                    state.SyncPreBakalProgressFromRun(run, runtime.Catalog.PreBakal);
                    for (int i = 0; i < 3; i++)
                    {
                        state.PreBakalDragonStates[i] = 2;
                        state.PreBakalDragonHp[i] = 0;
                        state.PreBakalLocalGauges[i] = 0;
                        state.MarkPreBakalDragonZoneCleared(i);
                    }

                    state.PreBakalState = PreBakalStateCleared;
                    state.PreBakalSubState = PreBakalSubStateVictory;
                    runSeq = ++state.PreBakalRunCounter;
                    weekKey = state.WeekKey;

                    if (state.CountPreBakalDragonsKilled() >= runtime.Catalog.PreBakal.MinimumDragonKillsForReward
                        && !state.PreBakalClearRewardSent)
                    {
                        state.PreBakalClearRewardSent = true;
                        grantClearReward = true;
                    }
                }

                byte[]? n2292 = null;
                if (grantClearReward)
                {
                    string preBakalRunToken = settleKey != Guid.Empty ? settleKey.ToString("N") : runSeq.ToString();
                    var memberRewards = new List<Client110PreBakalMemberReward>(scope.OnlineMembers.Count);

                    foreach (var member in scope.OnlineMembers)
                    {
                        string memberKey = BuildPreBakalMemberKey(member.Account, member.Character);
                        int memberDragonKills;
                        lock (state.SyncRoot)
                        {
                            memberDragonKills = state.PreBakalMemberDragonKills.GetValueOrDefault(memberKey);
                        }

                        bool alreadyClaimedWeekly;
                        lock (member.OwnState.SyncRoot)
                        {
                            alreadyClaimedWeekly = member.OwnState.PreBakalWeeklyRewardClaimed;
                        }

                        // 国服严格门禁：本周奖励已领（[max weekly reward count] 1）或个人未参与击杀 >= 2 条龙（[kill boss count for reward] 2）-> NoRewardFlag = 1 不发奖
                        bool ineligible = runtime.StrictGates
                            && (alreadyClaimedWeekly
                                || (state.PreBakalMemberDragonKills.Count > 0
                                    && memberDragonKills < runtime.Catalog.PreBakal.MinimumDragonKillsForReward));

                        if (ineligible)
                        {
                            memberRewards.Add(new Client110PreBakalMemberReward(
                                MemberSlotIndex: member.Slot,
                                NoRewardFlag: 1,
                                Categories: [null, null, null, null, null, null]));
                            continue;
                        }

                        string memberSeed = $"prebakal:{weekKey}:{runSeq}:{preBakalRunToken}:{member.Account.Account}:{member.Character.Id}";
                        var preBakalEquips = RollPreBakalEquipments(runtime.Catalog.EquipmentRewards, memberSeed);
                        var grantItems = ImmutableArray.CreateBuilder<(uint, uint)>();
                        grantItems.Add((runtime.Catalog.PreBakal.ClearRewardBoxItemId, 88u));      // 爆龙王印章 x88 (约巴卡尔普通一半)
                        grantItems.Add((ItemBurningBakalSeal, 14u));                               // 燃烧的爆龙王印章 x14
                        grantItems.Add((runtime.Catalog.PreBakal.ClearRewardMaterialItemId, 33u)); // 龙之业火 x33
                        grantItems.Add((ItemBeryl, 100u));                                         // 金绿柱石 x100
                        foreach (uint equipId in preBakalEquips)
                            grantItems.Add((equipId, 1u));

                        lock (member.OwnState.SyncRoot)
                        {
                            member.OwnState.PreBakalWeeklyRewardClaimed = true;
                            member.OwnState.PendingRewards.Enqueue(new Client110LegionRewardGrant(
                                DeliveryKey: $"prebakal:{weekKey}:{preBakalRunToken}:{member.Account.Account}:{member.Character.Id}",
                                ContentCode: "pre_bakal",
                                MailSender: "机械崛起：开战",
                                MailTitle: "机械崛起：开战通关奖励",
                                MailBody: "已成功讨伐三龙并完成机械崛起：开战，请查收通关奖励。",
                                Items: grantItems.ToImmutable()));
                        }

                        var equipRewards = preBakalEquips
                            .Select(id => new Client110PreBakalRewardItem(id, 1u))
                            .ToArray();
                        memberRewards.Add(new Client110PreBakalMemberReward(
                            MemberSlotIndex: member.Slot,
                            NoRewardFlag: 0,
                            Categories:
                            [
                                [
                                    new Client110PreBakalRewardItem(runtime.Catalog.PreBakal.ClearRewardBoxItemId, 88u),
                                    new Client110PreBakalRewardItem(ItemBurningBakalSeal, 14u),
                                    new Client110PreBakalRewardItem(runtime.Catalog.PreBakal.ClearRewardMaterialItemId, 33u),
                                    new Client110PreBakalRewardItem(ItemBeryl, 100u)
                                ],
                                equipRewards.Length > 0 ? equipRewards : null,
                                null, null, null, null
                            ]));
                    }

                    n2292 = Client110LegionPreBakalPackets.Notice2292(clearSec, memberRewards);
                    lock (state.SyncRoot)
                    {
                        state.LastClearNoticeRunId = settleKey;
                        state.LastBasicRewardNotice = null;
                        state.LastAdditionalRewardNotice = null;
                        state.LastCloisterOperRewardNotice = null;
                        state.LastPreBakalRewardNotice = n2292;
                    }
                }

                await BroadcastPreBakalPanelsAsync(scope, context, sequence, runtime, token, includeCounts: true, clearRewardN2292: n2292);
                await NotifyContentClearedToPartyAsync(scope, sequence, runtime.Catalog.PreBakal.DungeonId, settleKey, 60, token);
                await context.RecordResultAsync("Client110PreBakalCleared", $"clearSec={clearSec}; rewarded={grantClearReward}; members={scope.OnlineMembers.Count}");
            }
        }

        private async ValueTask CreditDumplingPartyAsync(LegionPartyScope scope, Guid runId, int count, CancellationToken token)
        {
            if (runtime.Dumplings is not {} store || runId == Guid.Empty) return;
            foreach (var member in scope.OnlineMembers)
            {
                if (!member.Context.Session.Snapshot.Active) continue;
                try
                {
                    await store.CreditCompletionAsync(member.Account, $"managed:{runId:N}", count, token);
                }
                catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException)
                {
                    await member.Context.RecordResultAsync("DumplingCreditDeferred", ex.GetType().Name);
                }
            }
        }

        private async ValueTask NotifyContentClearedToPartyAsync(
            LegionPartyScope scope,
            ushort sequence,
            uint clearedDungeonId, Guid runId, int count,
            CancellationToken token)
        {
            await CreditDumplingPartyAsync(scope, runId, count, token);
            var callback = runtime.OnContentCleared;
            if (callback is null || clearedDungeonId == 0u)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                if (!member.Context.Session.Snapshot.Active)
                    continue;
                try
                {
                    await callback(member.Context, sequence, clearedDungeonId, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // 单成员活动进度同步失败绝不能阻断军团/开战主结算流程
                }
            }
        }

        private static void FinalizeLegionPopupMatrices(
            List<Client110LegionRewardItem>?[] basicLists,
            List<Client110LegionRewardItem>?[] extraLists,
            bool extraHasSeparatorHeader,
            ReadOnlySpan<bool> goldCardFlags,
            out IReadOnlyList<Client110LegionRewardItem>?[] basicMatrix,
            out IReadOnlyList<Client110LegionRewardItem>?[] extraMatrix,
            out bool hasAnyExtra)
        {
            hasAnyExtra = false;
            for (int s = 0; s < 4; s++)
            {
                if (extraLists[s] is { Count: > 0 })
                {
                    hasAnyExtra = true;
                    break;
                }
            }

            basicMatrix = new IReadOnlyList<Client110LegionRewardItem>?[4];
            extraMatrix = new IReadOnlyList<Client110LegionRewardItem>?[4];
            int[] independentSlots = Client110LegionPreBakalPackets.BasicIndependentSlotIndices; // {0, 1, 6, 10}
            int maxExtraSlots = extraHasSeparatorHeader ? 10 : 5;

            for (int s = 0; s < 4; s++)
            {
                var b = basicLists[s];
                var e = extraLists[s];
                if (b is null && e is null)
                    continue;

                b ??= [];
                e ??= [];
                // DNF.exe 0x1411c2be2 / 0x1411b9eef / 0x1411bdc60 / 0x1411badab 实证：
                // 1) N2260 仅槽位 {0, 1, 6, 10} 为独立展示槽；槽位 {2..5, 7..9} 会被客户端合并覆盖为 1 个加成槽并错乱累加数量；
                //    严禁写入合并槽后，N2260 精确产出 B (<=4) 个元素，不再产生多余的合并项。
                // 2) N2261 (伊斯/幽暗岛) 在 hasAnyExtra==true 时会额外插入 1 个分隔头 (flag=1)，故安全总展示上限为 B + 1 + E <= 7 (即 B + E <= 6)；
                //    N2324 (次元回廊) 不插分隔头，安全总展示上限为 B + E <= 7 (且 E <= 5)。
                // 3) 优先保留全部额外区高价值奖励（光迹/史诗/定制/贴膜/晶体/奖章），剩余名额全给基础材料；邮件 grantItems 始终 100% 全额发放。
                // 4) 金牌特效 (0x1411bdae0) 由 N2261/N2324 条目的 Field0C != 0 触发，且 0x1411badb5 循环覆写，故金牌时确保最后一项额外奖励 Field0C=1。
                int maxTotalItems = hasAnyExtra && extraHasSeparatorHeader ? 6 : 7;
                if (!hasAnyExtra)
                {
                    if (b.Count > independentSlots.Length)
                        b.RemoveRange(independentSlots.Length, b.Count - independentSlots.Length);
                    e.Clear();
                }
                else
                {
                    int extraCap = Math.Min(maxExtraSlots, maxTotalItems - 1);
                    if (e.Count > extraCap)
                    {
                        // 优先保留尾部高价值装备/贴膜/奖章，必要时保留第 0 项光迹 + 尾部高价值项
                        var kept = new List<Client110LegionRewardItem>(extraCap);
                        kept.Add(e[0]);
                        int tailCount = extraCap - 1;
                        kept.AddRange(e.GetRange(e.Count - tailCount, tailCount));
                        e = kept;
                    }

                    int basicCap = Math.Clamp(maxTotalItems - e.Count, 1, independentSlots.Length);
                    if (b.Count > basicCap)
                        b.RemoveRange(basicCap, b.Count - basicCap);

                    bool isGold = s < goldCardFlags.Length && goldCardFlags[s];
                    if (isGold && e.Count > 0)
                    {
                        // 保证最后一项可见额外奖励带 Field0C=1，避免被 0x1411badb5 后续项覆写回 0
                        e[^1] = e[^1] with { Field0C = 1 };
                    }
                }

                // 精确映射到 N2260 的 11 槽数组，仅填独立槽位 {0, 1, 6, 10}
                var sparseBasic = new Client110LegionRewardItem[11];
                for (int i = 0; i < sparseBasic.Length; i++)
                    sparseBasic[i] = Client110LegionRewardItem.Empty;
                for (int i = 0; i < b.Count && i < independentSlots.Length; i++)
                    sparseBasic[independentSlots[i]] = b[i];

                basicMatrix[s] = sparseBasic;
                extraMatrix[s] = e.ToArray();
            }
        }

        private static bool IsSameRoomNonLayerMoveReplay(WirePacket packet, LocalDungeonState run)
        {
            if (packet.Opcode != 45 || run.Room is not { } room)
                return false;
            try
            {
                var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
                return !move.Layer && move.X == room.X && move.Y == room.Y;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }

        private static uint? TryPeekRequestedDungeon(WirePacket packet)
        {
            if (packet.Opcode is 15 or 16 && packet.Body.Length >= 4)
                return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(0, 4));
            return null;
        }
    }
}
