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
    uint Gold = 0)
{
    public ImmutableArray<LocalClient110OptionLevelRule?> FlipRules { get; init; }
}

/// <summary>
/// 110CN 军团本（失落之地：伊斯大陆 81 + 大魔法师的次元回廊 84）与机械崛起：开战（82）端到端服务端状态机与路由模块。
/// - 显式注册专属 C2S 路由：C2042, C2043, C2044, C2045, C2046, C2058, C2079, C2064, C1645；
/// - 温和包装既有进大厅/选图/进图/移动/战斗/结算路由（C4/C35/C36/C15/C16/C37/C39/C45/C72/C117），
///   仅当玩家处于频道 81/84/82 或正处于对应军团/开战副本内时介入，对普通频道与普通副本 100% 透传零副作用；
/// - 默认宽松/单刷模式（strictGates=false）：允许 1 人直接开启伊斯四小龙、次元回廊 1~4 档（含超越难度）及机械崛起：开战；
///   strictGates=true 时按 <see cref="Client110LegionBakalCatalog"/> 校验名望与周次数并返回标准客户端错误码。
/// </summary>
public static partial class Client110LegionPreBakalModule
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
        Client110ClearRewardCatalog? clearRewards = null,
        IClient110DumplingHouseStore? dumplings = null,
        LocalPartyDungeonCoordinator? partyDungeons = null,
        bool enforceWeeklyQuotas = false,
        IClient110AdvancedDungeonStore? weeklyStore = null,
        LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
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
            MergeOpenEventIds(extraOpenEventIds, contentPhase),
            parties,
            Math.Max(0, preBakalStartCountdownMs),
            battlePass,
            onContentCleared, dumplings,
            enforceWeeklyQuotas: enforceWeeklyQuotas,
            weeklyStore: weeklyStore) { ClearRewards = clearRewards, PartyDungeons = partyDungeons };

        if (parties is not null) parties.ReadLegionProgress = runtime.ReadPartyProgress;
        return BuildRoutes(inner, runtime);
    }

    private static ImmutableArray<ushort> MergeOpenEventIds(IReadOnlyList<ushort>? extraOpenEventIds, LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
    {
        var seen = new HashSet<ushort>();
        var list = ImmutableArray.CreateBuilder<ushort>();
        if (extraOpenEventIds is not null)
        {
            for (int i = 0; i < extraOpenEventIds.Count; i++)
            {
                ushort id = extraOpenEventIds[i];
                if (id != 0 && LocalContentPhaseRules.IsEventAllowed(contentPhase, id) && seen.Add(id))
                    list.Add(id);
            }
        }
        foreach (ushort id in Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds)
        {
            if (id != 0 && LocalContentPhaseRules.IsEventAllowed(contentPhase, id) && seen.Add(id))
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
}
