using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN M1 七组高级地下城与特殊图服务端状态机与路由模块：
/// 1. 机械七战神实验室 (Town 140 Area 2 / Gate 323 / 400001561 + 400001392)
/// 2. 毁坏的寂静城 (Gate 328 / 100002627)
/// 3. 贵族机要：暮色 (Town 137 Area 1 / Gate 346 / 100003315)
/// 4. 白云溪谷 (Town 168 Area 5 / Gate 356 / 100003312)
/// 5. 索利达里斯 (Town 168 Area 7 / Gate 357 / 100003318)
/// 6. 代号：盖波加 (Channel 88 / Town 170 / Gate 355 / 100003322..3325)
/// 7. 共用半团本 (C1735/C1991) + 风暴逆鳞 (Gate 340) / 均衡仲裁者 (Gate 350)
///
/// 零回归红线：仅当请求属于上述 19 个专属 opcode，或玩家正处于频道 88 / M1 高级地下城活跃态时介入；
/// 其余频道与 100 级副本/洞察之眼 (C1735) 100% 透传零副作用。
/// </summary>
public static partial class Client110AdvancedDungeonModule
{
    public const ushort CodeNameGaeBolgChannelId = 88;
    public const ushort CodeNameGaeBolgTownId = 170;

    public const uint MeisterPhase1DungeonId = 400001561u;
    public const uint MeisterPhase2DungeonId = 400001392u;
    public const uint DcodDungeonId = 100002627u;
    public const uint NoblesseSemiDungeonId = 100003315u;
    public const uint WhiteCloudValleyDungeonId = 100003312u;
    public const uint SolidarisDungeonId = 100003318u;
    public const uint ArbitratorDungeonId = 100003305u;

    // DNF.exe 110CN 反汇编 + 实机内存快照(PID 26704) 铁证：
    // 5 个普通频道高级地下城结算界面使用 UI 0xa0 (0xe021d0)，其 F10/F12 按钮及 ESC 菜单等 21 处均调用
    // SemiRaidManager::0x18493d0() -> GetState(0x1842580)。只要 state ∈ {1,2,3,4,6} 就判定半团本仍活跃并将 F10/F12 全灰；
    // 只有下发 state=5 (END/FINISH; subState=1 通关清理并解除 0x14B498C3E 退图锁, subState=2 放弃/失败) 才会原生亮起 F12 返回城镇。
    private const int SemiRaidEndState = 5;
    private const uint SemiRaidClearSubState = 1u;
    private const uint SemiRaidAbortSubState = 2u;

    public static readonly uint[] GaeBolgStageDungeonIds = [100003322u, 100003323u, 100003324u, 100003325u];
    public const uint GaeBolgEnergyCoreItemId = 10341835u;      // 能量核心 (Shop 100000774 真实货币)
    public const uint GaeBolgSuperCoreBoxItemId = 10341839u;    // 超导能量核心礼盒 (Shop 100000774)
    public const uint MeisterGoldenBerylItemId = 10327283u;     // 金绿柱石 (110CN PVF 真实材料)
    public const uint MeisterHarmoniousCrystalItemId = 10327281u; // 炉岩核 (110CN PVF 真实材料)
    public const uint MeisterMistCoreItemId = 10345004u;        // 雾核 (110CN PVF 真实材料)

    // 代号：盖波加真实 PVF (contents/2023/codenamegaebolg/etc/codenamegaebolg.cos) 与 DNF.exe 常量
    private const uint GaeBolgUnselectedDifficulty = 4u;        // DNF.exe 0xa9d7c0 / 0xa8f556: 4=未选难度
    private const uint GaeBolgUnselectedStageDifficulty = 5u;   // DNF.exe 0xa9d7c0: 5=各层未选/未通关
    private const uint GaeBolgSelectionTimerSec = 30u;          // ACK 2098(+13) / ACK 2099(+25) 倒计时秒数
    private const uint GaeBolgMaxDifficultyReselectCount = 3u;  // [reselectable difficulty count max] 3
    private const uint GaeBolgRequiredFame = 31489u; // etc/dungeonetc/antievilinfo.etc, 100003322, all
    private const int GaeBolgLastReselectableStage = 2;         // [last reselectable difficulty stage] 2 (F1~F3 电梯)
    private const ushort GaeBolgWaitingAreaX = 600;             // [party waiting area] 170 2 600 200
    private const ushort GaeBolgWaitingAreaY = 200;
    private static readonly uint[] GaeBolgStageScoresF1To3 = [100u, 130u, 160u, 200u];
    private static readonly uint[] GaeBolgStageScoresF4 = [100u, 260u, 420u, 500u];
    private static readonly int[] GaeBolgSecurityDevicePool = [0, 1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 13];
    private static readonly uint[] GaeBolgAdviceGradeWeights = [380000u, 387500u, 190000u, 42500u]; // common/uncommon/rare/epic

    private readonly record struct GaeBolgAdviceEntry(uint Id, byte Grade, int MeisterGroup, uint Weight);

    // 真实七战神支援卡池 (id 1..36)：1..8 属性强化(common), 9..15 战神(common), 16..22(uncommon), 23..29(rare), 30..36(epic)
    private static readonly GaeBolgAdviceEntry[] GaeBolgAdvicePool =
    [
        new(1u, 0, -1, 100u), new(2u, 0, -1, 100u), new(3u, 0, -1, 100u), new(4u, 0, -1, 100u),
        new(5u, 0, -1, 100u), new(6u, 0, -1, 100u), new(7u, 0, -1, 100u), new(8u, 0, -1, 100u),
        new(9u, 0, 0, 50u), new(10u, 0, 1, 50u), new(11u, 0, 2, 50u), new(12u, 0, 3, 50u),
        new(13u, 0, 4, 50u), new(14u, 0, 5, 50u), new(15u, 0, 6, 50u),
        new(16u, 1, 0, 100u), new(17u, 1, 1, 100u), new(18u, 1, 2, 100u), new(19u, 1, 3, 100u),
        new(20u, 1, 4, 100u), new(21u, 1, 5, 100u), new(22u, 1, 6, 100u),
        new(23u, 2, 0, 100u), new(24u, 2, 1, 100u), new(25u, 2, 2, 100u), new(26u, 2, 3, 100u),
        new(27u, 2, 4, 100u), new(28u, 2, 5, 100u), new(29u, 2, 6, 100u),
        new(30u, 3, 0, 100u), new(31u, 3, 1, 100u), new(32u, 3, 2, 100u), new(33u, 3, 3, 100u),
        new(34u, 3, 4, 100u), new(35u, 3, 5, 100u), new(36u, 3, 6, 100u)
    ];

    // 机械七战神 2 阶段 (400001392) 4 名领主怪物代码，依次映射 N2181 partProgress[0..3]
    private static readonly uint[] MeisterBossMonsterCodes =
    [
        407003280u, // 0: GB-2 伊甸泰特
        407003556u, // 1: GB-3 恩内基
        407002200u, // 2: GB-4 迪利格恩
        407003879u  // 3: GB-5 迷失之斯塔克
    ];

    private static readonly ushort[] OwnedOpcodes =
    [
        Client110AdvancedDungeonPackets.MeisterStartOpcode,               // 1986
        Client110AdvancedDungeonPackets.MeisterSetBoardingOpcode,         // 1987
        Client110AdvancedDungeonPackets.MeisterChangeRoleOpcode,          // 1988
        Client110AdvancedDungeonPackets.MeisterRidableHpOpcode,           // 1989
        Client110AdvancedDungeonPackets.MeisterAttackedInterceptorOpcode, // 1990
        Client110AdvancedDungeonPackets.SemiRaidVoteOpcode,               // 1991
        Client110AdvancedDungeonPackets.DcodStartOpcode,                  // 2007
        Client110AdvancedDungeonPackets.DcodPickupAttributeOpcode,        // 2008
        Client110AdvancedDungeonPackets.DcodUseAttributeOpcode,           // 2009
        Client110AdvancedDungeonPackets.MeisterHackingOpcode,             // 2036
        Client110AdvancedDungeonPackets.MeisterPhase1SkipOpcode,          // 2062
        Client110AdvancedDungeonPackets.NoblesseSemiStartOpcode,          // 2083
        Client110AdvancedDungeonPackets.GaeBolgStartOpcode,               // 2097
        Client110AdvancedDungeonPackets.GaeBolgDifficultySelectOpcode,    // 2098
        Client110AdvancedDungeonPackets.GaeBolgAdviceSelectOpcode,        // 2099
        Client110AdvancedDungeonPackets.UnknownForestStartOpcode,         // 2127
        Client110AdvancedDungeonPackets.WhiteCloudValleyStartOpcode,      // 2129
        Client110AdvancedDungeonPackets.WhiteCloudValleyDieMonsterOpcode, // 2130
        Client110AdvancedDungeonPackets.SolidarisStartOpcode,             // 2131
        Client110AdvancedDungeonPackets.SolidarisUseBuffOpcode            // 2132
    ];

    private static readonly ushort[] WrappedOpcodes =
    [
        4, 12, 13, 14, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143,
        Client110LegionPreBakalPackets.PartyMovieSkipOpcode,        // 1645 (盖波加 F4 胜利演出收尾)
        Client110AdvancedDungeonPackets.SemiRaidFailOpcode,         // 1735 (共用放弃半团本)
        Client110BakalRaidPackets.DungeonDirectMoveOpcode           // 2061 (盖波加 F1~F3 电梯跨区推进)
    ];

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Func<DateTimeOffset>? clock = null,
        ILocalItemTemplates? itemTemplates = null,
        Action<IEnumerable<uint>>? prepareItems = null,
        LocalPartyWorld? parties = null,
        Client110LegionEquipmentRewardPool? equipmentPool = null,
        LocalPartyDungeonCoordinator? partyDungeons = null,
        IClient110AdvancedDungeonStore? advancedStore = null,
        int startCountdownMs = 0,
        Client110ClearRewardCatalog? clearRewards = null,
        LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var runtime = new RuntimeState(clock ?? (() => DateTimeOffset.UtcNow), itemTemplates, prepareItems, parties, equipmentPool, partyDungeons, advancedStore, startCountdownMs, contentPhase) { ClearRewards = clearRewards };
        _activeClearCardContextResolver = runtime.ResolveClearCardContextForChar;
        _activeRuntime = runtime;
        var owned = new HashSet<ushort>(OwnedOpcodes);
        var wrapped = new HashSet<ushort>(WrappedOpcodes);
        bool sawSemiRaidFail = false;
        bool sawDirectMove = false;
        bool sawPartyMovieSkip = false;

        foreach (var route in inner)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            {
                if (owned.Contains(route.Key.Opcode))
                    continue;
                if (wrapped.Contains(route.Key.Opcode))
                {
                    if (route.Key.Opcode == Client110AdvancedDungeonPackets.SemiRaidFailOpcode)
                        sawSemiRaidFail = true;
                    else if (route.Key.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode)
                        sawDirectMove = true;
                    else if (route.Key.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipOpcode)
                        sawPartyMovieSkip = true;
                    yield return new(route.Key, new WrappedHandler(route.Value, runtime));
                    continue;
                }
            }
            yield return route;
        }

        var handler = new OwnedHandler(runtime);
        foreach (ushort op in OwnedOpcodes)
            yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op), handler);
        if (!sawSemiRaidFail)
            yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110AdvancedDungeonPackets.SemiRaidFailOpcode),
                new WrappedHandler(new FallbackRejectHandler(), runtime));
        if (!sawDirectMove)
            yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110BakalRaidPackets.DungeonDirectMoveOpcode),
                new WrappedHandler(new FallbackDirectMoveHandler(), runtime));
        if (!sawPartyMovieSkip)
            yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110LegionPreBakalPackets.PartyMovieSkipOpcode),
                new WrappedHandler(new FallbackPartyMovieSkipHandler(), runtime));
    }

    public static bool IsM1AdvancedDungeon(uint dungeonId)
        => LocalPartyDungeonCoordinator.IsClient110AdvancedSemiRaidDungeon(dungeonId);

    private static uint ResolveCharacterId(RouteContext context)
        => context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id ?? 0u;

    private static int ResolveSpecialChannelId(RouteContext context)
        => context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby } ch
            ? ch.SpecialChannelId
            : 0;

    private static ushort ResolveCurrentArea(RouteContext context)
    {
        var snap = context.Session.Snapshot;
        if (snap.Get<LocalChannelState>() is { Position: { } pos })
            return pos.Area;
        if (snap.Get<LocalAccountSnapshot>()?.Selected is { } ch)
            return ch.Area;
        return 0;
    }

    private static ValueTask SendReplyAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static async ValueTask BroadcastNoticesAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        IReadOnlyList<(ushort Opcode, byte[] Body)> notices,
        CancellationToken token,
        Func<GameSession, bool>? peerDeliveryGuard = null)
    {
        if (notices.Count == 0)
            return;

        for (int i = 0; i < notices.Count; i++)
            await SendNoticeAsync(senderContext, notices[i].Opcode, sequence, notices[i].Body, token);

        if (scope.OnlineMembers.Count <= 1)
            return;

        byte[][]? frames = null;
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Peer.Session == senderContext.Session || member.Peer.TrySendBatch is null)
                continue;

            frames ??= notices
                .Select(n => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, n.Opcode, 0, n.Body))
                .ToArray();
            var peerSession = member.Peer.Session;
            member.Peer.TrySendBatchChunked(frames, () => peerSession.Snapshot.Active
                && (peerDeliveryGuard?.Invoke(peerSession) ?? true));
        }
    }

    private sealed class FallbackRejectHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Client110SemiRaidIgnored", "No active semi-raid to abort"));
    }

    private sealed class FallbackDirectMoveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110BakalRaidPackets.Ack2061DirectMoveRejected(4), token);
            return new("Client110DirectMoveIgnored", "No active direct-move dungeon context");
        }
    }

    private sealed class FallbackPartyMovieSkipHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Client110PartyMovieSkipIgnored", "No active party movie skip context"));
    }
}
