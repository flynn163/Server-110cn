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

    private enum ActiveKind
    {
        None = 0,
        Meister = 1,
        Dcod = 2,
        NoblesseSemi = 3,
        WhiteCloudValley = 4,
        Solidaris = 5,
        GaeBolg = 6,
        UnknownForest = 7
    }

    private sealed class CharacterState
    {
        public readonly object SyncRoot = new();
        public ActiveKind Active = ActiveKind.None;
        public CancellationTokenSource? StartCountdownCts;
        public Guid ActiveStartToken;

        public void CancelStartCountdownLocked()
        {
            if (StartCountdownCts is { } cts)
            {
                StartCountdownCts = null;
                try { cts.Cancel(); } catch { }
            }
        }

        // 机械七战神实验室
        public int MeisterPhase = -1;
        public int MeisterState = 7;
        public uint MeisterSecurityLevel;
        public int MeisterRidableHp = 100;
        public bool MeisterPhase1Completed;
        public bool MeisterPhase1Exited;
        public bool MeisterPhase2RewardGranted;
        public uint MeisterStartedAtUnix;
        public ulong MeisterRound;
        public uint MeisterClearCounter;
        public readonly int[] MeisterBoarding = [-1, -1, -1, -1, -1, -1, -1, -1];
        public readonly int[] MeisterMemberRoles = [4, 4, 4, 4];
        public readonly uint[] MeisterPartProgress = new uint[4];
        public readonly List<Client110GridCoord> MeisterClearedGrids = [];
        public readonly HashSet<Client110GridCoord> MeisterBossGrids = [];
        public readonly HashSet<uint> MeisterEnhancedMembers = [];
        public readonly Queue<MeisterPendingReward> PendingMeisterRewards = new();

        // 共用半团本多人投票状态
        public bool MeisterVoteActive;
        public uint MeisterVoteType;
        public readonly uint[] MeisterVoteVotes = new uint[8];

        public void ResetMeisterVoteLocked()
        {
            MeisterVoteActive = false;
            MeisterVoteType = 0;
            Array.Clear(MeisterVoteVotes);
        }

        // 毁坏的寂静城
        public int DcodState = 7;
        public uint DcodStartedAtUnix;
        public int DcodDifficulty;
        public bool DcodRewardGranted;
        public uint DcodClearCounter;
        public readonly HashSet<uint> DcodEnhancedMembers = [];
        public readonly byte[] DcodAttributes = new byte[5];

        // 贵族机要：暮色
        public int NoblesseSemiState = 7;
        public uint NoblesseSemiStartedAtUnix;
        public int NoblesseSemiDifficulty;
        public bool NoblesseSemiUsedEnhancedTicket;
        public readonly HashSet<uint> NoblesseSemiEnhancedMembers = [];
        public bool NoblesseSemiEnteredDungeon;
        public bool NoblesseSemiRewardGranted;
        public bool NoblesseSemiVoltScriptedKill;
        public uint NoblesseSemiRunCounter;
        public readonly List<Client110NoblesseSemiGridNode> NoblesseSemiNodes = BuildNoblesseSemiNodes(0u);
        public readonly Queue<NoblesseSemiPendingReward> PendingNoblesseSemiRewards = new();

        // 白云溪谷
        public int WcvState = 7;
        public uint WcvStartedAtUnix;
        public uint WcvProgressScore;
        public sbyte WcvDifficulty = 0;
        public uint WcvMissionNo = 1;
        public uint WcvMissionTarget = 20;
        public uint WcvMissionProgress;
        public bool WcvMissionCompleted;
        public bool WcvRewardGranted;
        public uint WcvClearCounter;

        // 索利达里斯
        public int SolidarisState = 7;
        public uint SolidarisStartedAtUnix;
        public int SolidarisDifficulty;
        public int SolidarisCurrentX;
        public int SolidarisCurrentY;
        public bool SolidarisRewardGranted;
        public uint SolidarisClearCounter;
        public readonly List<Client110SolidarisShipNode> SolidarisNodes = [];
        public readonly uint[] SolidarisBuffLevels = new uint[11];

        // 未知之森 (ch87)
        public int UnknownForestState = 7;
        public int UnknownForestSubState;
        public uint UnknownForestStartedAtUnix;
        public uint UnknownForestDungeonId = UnknownForestNormalDungeonId;
        public bool UnknownForestCleared;
        public uint UnknownForestClearCounter;
        public byte[]? LastUnknownForestRewardNotice;
        public readonly HashSet<uint> UnknownForestTownRewardPushedChars = [];

        // 寂静城 / 白云溪谷 / 索利达里斯 / 未知之森 兜底重发队列（通关瞬间直发失败时回城重试）
        public readonly Queue<SimpleAdvancedPendingReward> PendingSimpleRewards = new();

        // 代号：盖波加 (ch88)
        public int GaeBolgStage = -1;
        public int GaeBolgState = 7;
        public uint GaeBolgSubState;
        public uint GaeBolgDifficulty = GaeBolgUnselectedDifficulty;
        public uint GaeBolgTotalScore;
        public uint GaeBolgRetryCount;
        public uint GaeBolgStartedAtUnix;
        public uint GaeBolgClearCounter;
        public int GaeBolgDirectMoveInProgress;
        public bool GaeBolgStageCleared;
        public bool GaeBolgHerzCleared;
        public bool GaeBolgF4Cleared;
        public byte[]? LastGaeBolgRewardNotice;
        public readonly HashSet<uint> GaeBolgTownRewardPushedChars = [];
        public readonly uint[] GaeBolgStageDiffs =
        [
            GaeBolgUnselectedStageDifficulty,
            GaeBolgUnselectedStageDifficulty,
            GaeBolgUnselectedStageDifficulty,
            GaeBolgUnselectedStageDifficulty
        ];
        public readonly bool[] GaeBolgStageScored = new bool[4];
        // 4 名队员 × F1~F3 三阶段已选七战神支援卡 Buff (N2361[+0x52..+0x81])
        public readonly int[] GaeBolgMemberAdviceIds12 = [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1];
        // 每名队员独立电梯候选 3 卡 / 候选阶段 / 预选高亮索引 (4 × 3)
        public readonly uint[] GaeBolgAdviceCandidates = new uint[12];
        public readonly int[] GaeBolgAdviceCandidateStages = [-1, -1, -1, -1];
        public readonly uint[] GaeBolgAdviceHighlightedIndices = new uint[4];
        // 4 阶段 × 3 槽安全装置 (构建 N2361 时按当前层切片填入 N2361[+0x46..+0x51])
        public readonly int[] GaeBolgSecurityDevices12 = [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1];
        public readonly Queue<GaeBolgPendingReward> PendingGaeBolgRewards = new();

        public void ClearGaeBolgAdviceCandidatesLocked()
        {
            Array.Clear(GaeBolgAdviceCandidates);
            Array.Fill(GaeBolgAdviceCandidateStages, -1);
            Array.Clear(GaeBolgAdviceHighlightedIndices);
        }

        public void ResetGaeBolgLocked()
        {
            GaeBolgStage = -1;
            GaeBolgState = 7;
            GaeBolgSubState = 0;
            GaeBolgDifficulty = GaeBolgUnselectedDifficulty;
            GaeBolgTotalScore = 0;
            GaeBolgRetryCount = 0;
            GaeBolgStartedAtUnix = 0;
            GaeBolgStageCleared = false;
            GaeBolgHerzCleared = false;
            GaeBolgF4Cleared = false;
            LastGaeBolgRewardNotice = null;
            GaeBolgTownRewardPushedChars.Clear();
            Array.Fill(GaeBolgStageDiffs, GaeBolgUnselectedStageDifficulty);
            Array.Clear(GaeBolgStageScored);
            Array.Fill(GaeBolgMemberAdviceIds12, -1);
            ClearGaeBolgAdviceCandidatesLocked();
            Array.Fill(GaeBolgSecurityDevices12, -1);
        }

        public static List<Client110NoblesseSemiGridNode> BuildNoblesseSemiNodes(uint seed)
        {
            // 严格对齐 110CN Script.pvf contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid.cos：
            // - 起点 (0,1)=30 (Start)，固定 4 领主 (1,1)=20(VoltMX3), (2,1)=21(KingDestroyer), (3,1)=22(MadRike), (4,1)=23(Rupert)
            // - 最终 Boss (5,1)=31 (Boss)
            // - [buff random grid] 6 格中随机 2 格赋予 Buff1(1) / Buff2(2)
            // - [bonus random grid] 4 格中随机 2 格赋予 Bonus 绿名 (10..15 中互异 2 个)
            var nodes = new List<Client110NoblesseSemiGridNode>(10)
            {
                new(30u, 0, 1, 1),
                new(20u, 1, 1, 0),
                new(21u, 2, 1, 0),
                new(22u, 3, 1, 0),
                new(23u, 4, 1, 0),
                new(31u, 5, 1, 0)
            };

            (byte X, byte Y)[] buffCandidates = [(0, 0), (1, 0), (2, 0), (0, 2), (1, 2), (2, 2)];
            int b1 = (int)(seed % (uint)buffCandidates.Length);
            int b2 = (int)((seed / 6u + 1u + (seed % 5u)) % (uint)buffCandidates.Length);
            if (b2 == b1)
                b2 = (b1 + 1) % buffCandidates.Length;
            nodes.Add(new(1u, buffCandidates[b1].X, buffCandidates[b1].Y, 0));
            nodes.Add(new(2u, buffCandidates[b2].X, buffCandidates[b2].Y, 0));

            (byte X, byte Y)[] bonusCandidates = [(3, 0), (4, 0), (3, 2), (4, 2)];
            int n1 = (int)((seed / 7u) % (uint)bonusCandidates.Length);
            int n2 = (int)((n1 + 1 + (seed % 3u)) % (uint)bonusCandidates.Length);
            uint attr1 = 10u + (seed % 6u);
            uint attr2 = 10u + ((attr1 - 10u + 1u + (seed / 11u) % 5u) % 6u);
            nodes.Add(new(attr1, bonusCandidates[n1].X, bonusCandidates[n1].Y, 0));
            nodes.Add(new(attr2, bonusCandidates[n2].X, bonusCandidates[n2].Y, 0));

            return nodes;
        }
    }

    private sealed record GaeBolgPendingReward(string DeliveryKey, uint TotalScore, ImmutableArray<(uint ItemId, uint Count)> Items);

    private sealed record MeisterPendingReward(string DeliveryKey, uint ClearedBossCount, ImmutableArray<(uint ItemId, uint Count)> Items);

    private sealed record NoblesseSemiPendingReward(
        string DeliveryKey,
        int Difficulty,
        bool UsedEnhancedTicket,
        uint ClearedLordCount,
        ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> Items);

    private sealed record MeisterScopeMember(RouteContext Peer, uint CharId, int PartySlot);

    private sealed record MeisterScope(
        uint StateKey,
        CharacterState State,
        int SenderSlot,
        bool IsMultiMemberParty,
        List<MeisterScopeMember> OnlineMembers,
        LocalPartyRoster? Roster = null,
        byte LeaderSlot = 0);

    private sealed class RuntimeState(
        Func<DateTimeOffset> clock,
        ILocalItemTemplates? itemTemplates,
        Action<IEnumerable<uint>>? prepareItems,
        LocalPartyWorld? parties,
        Client110LegionEquipmentRewardPool? equipmentPool,
        LocalPartyDungeonCoordinator? partyDungeons,
        IClient110AdvancedDungeonStore? advancedStore,
        int startCountdownMs = 0)
    {
        public readonly ConcurrentDictionary<uint, CharacterState> Characters = new();
        public readonly ConcurrentDictionary<Guid, CharacterState> PartyStates = new();
        public Func<DateTimeOffset> Clock { get; } = clock;
        public ILocalItemTemplates? ItemTemplates { get; } = itemTemplates;
        public Action<IEnumerable<uint>>? PrepareItems { get; } = prepareItems;
        public LocalPartyWorld? Parties { get; } = parties;
        public LocalPartyDungeonCoordinator? PartyDungeons { get; } = partyDungeons;
        public Client110LegionEquipmentRewardPool? EquipmentPool { get; } = equipmentPool;
        public IClient110AdvancedDungeonStore? AdvancedStore { get; } = advancedStore;
        public int StartCountdownMs { get; } = Math.Max(0, startCountdownMs);
        public object PrepareLock { get; } = new();

        public CharacterState GetOrCreate(uint characterId)
            => Characters.GetOrAdd(characterId, static _ => new CharacterState());

        public CharacterState GetOrCreatePartyState(Guid generation)
        {
            if (Parties is { } parties && PartyStates.Count > 16)
            {
                foreach (var key in PartyStates.Keys)
                {
                    if (key != generation && !parties.ContainsGeneration(key))
                        PartyStates.TryRemove(key, out _);
                }
            }
            return PartyStates.GetOrAdd(generation, static _ => new CharacterState());
        }

        public uint NowUnix() => checked((uint)Math.Max(0, Clock().ToUnixTimeSeconds()));

        public Client110AdvancedClearCardContext ResolveClearCardContextForChar(uint charId, uint dungeonId, Guid partyGeneration = default)
        {
            CharacterState? found = null;
            if (partyGeneration != Guid.Empty && PartyStates.TryGetValue(partyGeneration, out var byRunParty))
            {
                found = byRunParty;
            }
            else if (Parties?.ForCharacter(charId) is { } activeRoster
                && PartyStates.TryGetValue(activeRoster.Generation, out var byRoster))
            {
                found = byRoster;
            }
            else if (Characters.TryGetValue(charId, out var own))
            {
                found = own;
            }

            if (found is null)
                return default;

            lock (found.SyncRoot)
            {
                return dungeonId switch
                {
                    MeisterPhase2DungeonId => new Client110AdvancedClearCardContext(
                        UsedEnhancedTicket: found.MeisterEnhancedMembers.Contains(charId),
                        MeisterClearedBossCount: (uint)found.MeisterPartProgress.Count(p => p > 0)),
                    DcodDungeonId => new Client110AdvancedClearCardContext(
                        UsedEnhancedTicket: found.DcodEnhancedMembers.Contains(charId)),
                    NoblesseSemiDungeonId => new Client110AdvancedClearCardContext(
                        UsedEnhancedTicket: found.NoblesseSemiEnhancedMembers.Contains(charId)
                            || (found.NoblesseSemiUsedEnhancedTicket && found.NoblesseSemiEnhancedMembers.Count == 0),
                        NoblesseVoltScriptedKill: found.NoblesseSemiVoltScriptedKill,
                        NoblesseClearedLordCount: (uint)found.NoblesseSemiNodes.Count(n => n.RoomAttrType is >= 20u and <= 23u && n.Cleared != 0)),
                    WhiteCloudValleyDungeonId => new Client110AdvancedClearCardContext(
                        WcvMissionCompleted: found.WcvMissionCompleted),
                    _ => default
                };
            }
        }

        private static bool MatchesDungeonStateLocked(CharacterState s, uint dungeonId) => dungeonId switch
        {
            MeisterPhase2DungeonId => s.Active == ActiveKind.Meister || s.MeisterPhase == 1 || s.MeisterState is 2 or 4 or SemiRaidEndState,
            DcodDungeonId => s.Active == ActiveKind.Dcod || s.DcodState is 2 or 3 or SemiRaidEndState,
            NoblesseSemiDungeonId => s.Active == ActiveKind.NoblesseSemi || s.NoblesseSemiState is 2 or 3 or SemiRaidEndState,
            WhiteCloudValleyDungeonId => s.Active == ActiveKind.WhiteCloudValley || s.WcvState is 2 or 3 or SemiRaidEndState,
            SolidarisDungeonId => s.Active == ActiveKind.Solidaris || s.SolidarisState is 2 or 3 or SemiRaidEndState,
            _ => false
        };

        public MeisterScope ResolveMeisterScope(RouteContext context, uint charId)
        {
            LocalPartyRoster? soloOrPartyRoster = null;
            if (Parties is { } parties
                && LocalPartyModule.CaptureScope(context.Session, context.ChannelId, ready: false) is { } identity)
            {
                soloOrPartyRoster = parties.For(identity);
                // 2 人组队开局后若 1 人中途掉线/退队/被踢，roster 仍保留 1 人且 Generation 不变：
                // 只要 PartyStates 已持有该 Generation 的进度，必须继续绑定，防止幸存者状态机切空导致 P1->P2、盖波加电梯与 C1735 放弃全部锁死！
                if (soloOrPartyRoster is { } roster
                    && (roster.Members.Length >= 2 || PartyStates.ContainsKey(roster.Generation)))
                {
                    var leaderMember = roster.Members.FirstOrDefault(m => m.Identity.Session.Id == roster.Leader);
                    uint stateKey = leaderMember is not null
                        ? leaderMember.Identity.Character
                        : roster.Members.MinBy(m => m.Slot)!.Identity.Character;
                    byte leaderSlot = leaderMember?.Slot ?? roster.Members.MinBy(m => m.Slot)!.Slot;

                    int senderSlot = 0;
                    var members = new List<MeisterScopeMember>(roster.Members.Length);
                    foreach (var member in roster.Members.OrderBy(m => m.Slot))
                    {
                        int slot = Math.Clamp((int)member.Slot, 0, roster.Settings.Client110UnknownForest ? 5 : 3);
                        if (member.Identity.Session == context.Session)
                        {
                            senderSlot = slot;
                            members.Add(new(context, charId, slot));
                            continue;
                        }

                        var peer = context.OnlinePeer(member.Identity.Session.Id);
                        if (peer is null || !peer.Session.Snapshot.Active || peer.ChannelId != context.ChannelId)
                            continue;
                        var peerAccount = peer.Session.Snapshot.Get<LocalAccountSnapshot>();
                        if (peerAccount is not { Selected: { } peerChar } || !LocalEntryRules.Owns(peerAccount, peer.Session.Id))
                            continue;
                        members.Add(new(peer, peerChar.Id, slot));
                    }

                    if (members.Count == 0)
                        members.Add(new(context, charId, senderSlot));

                    return new MeisterScope(
                        stateKey,
                        GetOrCreatePartyState(roster.Generation),
                        senderSlot,
                        IsMultiMemberParty: roster.Members.Length >= 2,
                        members,
                        Roster: roster,
                        LeaderSlot: leaderSlot);
                }
            }

            byte soloLeaderSlot = soloOrPartyRoster?.Members.FirstOrDefault(m => m.Identity.Session == context.Session)?.Slot ?? 0;
            return new MeisterScope(
                charId,
                GetOrCreate(charId),
                SenderSlot: 0,
                IsMultiMemberParty: false,
                [new(context, charId, 0)],
                Roster: soloOrPartyRoster,
                LeaderSlot: soloLeaderSlot);
        }
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Func<DateTimeOffset>? clock = null,
        ILocalItemTemplates? itemTemplates = null,
        Action<IEnumerable<uint>>? prepareItems = null,
        LocalPartyWorld? parties = null,
        Client110LegionEquipmentRewardPool? equipmentPool = null,
        LocalPartyDungeonCoordinator? partyDungeons = null,
        IClient110AdvancedDungeonStore? advancedStore = null,
        int startCountdownMs = 0)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var runtime = new RuntimeState(clock ?? (() => DateTimeOffset.UtcNow), itemTemplates, prepareItems, parties, equipmentPool, partyDungeons, advancedStore, startCountdownMs);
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

    private static async ValueTask BroadcastGaeBolgInfoAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        CharacterState gbState,
        uint now,
        CancellationToken token,
        byte[]? rewardNoticeBefore = null,
        byte[]? rewardNoticeAfter = null)
    {
        byte[] senderInfo;
        var peerFrames = scope.OnlineMembers.Count > 1
            ? new List<(RouteContext Peer, byte[][] Frames)>(scope.OnlineMembers.Count - 1)
            : null;

        lock (gbState.SyncRoot)
        {
            senderInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(scope.SenderSlot, 0, 3));
            if (peerFrames is not null)
            {
                for (int i = 0; i < scope.OnlineMembers.Count; i++)
                {
                    var member = scope.OnlineMembers[i];
                    if (member.Peer.Session == senderContext.Session || member.Peer.TrySendBatch is null)
                        continue;
                    byte[] memberInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(member.PartySlot, 0, 3));
                    var list = new List<byte[]>(3);
                    if (rewardNoticeBefore is not null)
                        list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, rewardNoticeBefore));
                    list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, 0, memberInfo));
                    if (rewardNoticeAfter is not null)
                        list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, rewardNoticeAfter));
                    peerFrames.Add((member.Peer, list.ToArray()));
                }
            }
        }

        if (rewardNoticeBefore is not null)
            await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, rewardNoticeBefore, token);
        await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, sequence, senderInfo, token);
        if (rewardNoticeAfter is not null)
            await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, rewardNoticeAfter, token);

        if (peerFrames is not null)
        {
            for (int i = 0; i < peerFrames.Count; i++)
            {
                var (peer, frames) = peerFrames[i];
                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
            }
        }
    }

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

    private sealed class OwnedHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint charId = ResolveCharacterId(context);
            if (charId == 0)
            {
                if (packet.Opcode is not (Client110AdvancedDungeonPackets.MeisterSetBoardingOpcode
                    or Client110AdvancedDungeonPackets.MeisterRidableHpOpcode
                    or Client110AdvancedDungeonPackets.MeisterHackingOpcode
                    or Client110AdvancedDungeonPackets.MeisterPhase1SkipOpcode
                    or Client110AdvancedDungeonPackets.SemiRaidVoteOpcode
                    or Client110AdvancedDungeonPackets.DcodPickupAttributeOpcode
                    or Client110AdvancedDungeonPackets.DcodUseAttributeOpcode))
                {
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        BuildStartFailureAck(packet.Opcode, 4), token);
                }
                return new("Client110AdvancedDungeonRejected", "No selected character");
            }

            var state = runtime.GetOrCreate(charId);
            uint now = runtime.NowUnix();

            switch (packet.Opcode)
            {
                // ---------------- 1. 机械七战神实验室 ----------------
                case Client110AdvancedDungeonPackets.MeisterStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        MeisterPhase1DungeonId, "机械七战神实验室", MeisterMinFame, token))
                        return new("Client110MeisterStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var meisterTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.MeisterLaboratory, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(scope, context, packet, runtime,
                        "meister", "机械七战神实验室", 30,
                        meisterTickets.OptionalTickets, meisterTickets.FreeFatigueTickets, token,
                        priorityTickets: meisterTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110MeisterStartRejected", "Entry fatigue/ticket unavailable");
                    var meisterState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = Guid.NewGuid();
                    byte[] info1;
                    byte[]? info2 = null;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.CancelStartCountdownLocked();
                        meisterState.Active = ActiveKind.Meister;
                        meisterState.ActiveStartToken = runToken;
                        meisterState.MeisterPhase = 0;
                        meisterState.MeisterState = useCountdown ? 1 : 2;
                        meisterState.MeisterSecurityLevel = 0;
                        meisterState.MeisterRidableHp = 100;
                        meisterState.MeisterPhase1Completed = false;
                        meisterState.MeisterPhase1Exited = false;
                        meisterState.MeisterPhase2RewardGranted = false;
                        meisterState.MeisterStartedAtUnix = now;
                        meisterState.MeisterRound++;
                        Array.Fill(meisterState.MeisterBoarding, -1);
                        Array.Fill(meisterState.MeisterMemberRoles, 4);
                        Array.Clear(meisterState.MeisterPartProgress);
                        meisterState.MeisterClearedGrids.Clear();
                        meisterState.MeisterBossGrids.Clear();
                        meisterState.MeisterEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (IsEnhancedMeisterTicket(ct.ConsumedTicketId))
                                meisterState.MeisterEnhancedMembers.Add(ct.CharacterId);
                        }
                        meisterState.ResetMeisterVoteLocked();
                        info1 = BuildMeisterInfo(meisterState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, MeisterPhase1DungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Meister, MeisterPhase1DungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                            (s, t) => BuildMeisterInfo(s, stateOverride: 2, t),
                            (s, t) => { s.MeisterState = 2; s.MeisterStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110MeisterStarted", useCountdown ? $"Meister phase 1 countdown={runtime.StartCountdownMs}ms" : "Meister phase 1 started");
                }

                case Client110AdvancedDungeonPackets.MeisterSetBoardingOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1987(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[] info;
                    lock (meisterState.SyncRoot)
                    {
                        for (int i = 0; i < Math.Min(8, req.BoardingSlots.Length); i++)
                            meisterState.MeisterBoarding[i] = req.BoardingSlots[i];
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    // 客户端无 ACK 1987 handler，直接向全队推送 N2181 同步最新乘员状态
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    return new("Client110MeisterBoardingUpdated", "Boarding updated");
                }

                case Client110AdvancedDungeonPackets.MeisterChangeRoleOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1988(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    int slot = Math.Clamp(scope.SenderSlot, 0, 3);
                    byte[] info;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterMemberRoles[slot] = (int)req.RoleOrSlot;
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    return new("Client110MeisterRoleChanged", $"slot={slot},role={req.RoleOrSlot}");
                }

                case Client110AdvancedDungeonPackets.MeisterRidableHpOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1989(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[]? info = null;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterRidableHp = Math.Clamp(req.RemainHpPercent, 0, 100);
                        if (req.RemainHpPercent <= 0
                            && meisterState.Active == ActiveKind.Meister
                            && meisterState.MeisterPhase == 0)
                        {
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterState = 3;
                            info = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        }
                    }
                    if (info is not null)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    }
                    return new("Client110MeisterRidableHpSynced", $"hp={req.RemainHpPercent}");
                }

                case Client110AdvancedDungeonPackets.MeisterAttackedInterceptorOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    int remainHp;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterRidableHp = Math.Max(0, meisterState.MeisterRidableHp - 10);
                        remainHp = meisterState.MeisterRidableHp;
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    return new("Client110MeisterInterceptorHit", $"hp={remainHp}");
                }

                case Client110AdvancedDungeonPackets.MeisterHackingOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2036(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[] info;
                    uint securityLevel;
                    uint alertState = req.IsSuccess == 0 ? 1u : 0u;
                    lock (meisterState.SyncRoot)
                    {
                        if (req.IsSuccess == 0 && meisterState.MeisterSecurityLevel < 3)
                            meisterState.MeisterSecurityLevel++;
                        securityLevel = meisterState.MeisterSecurityLevel;
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    // 客户端无 ACK 2036 handler，直接向全队推送电脑状态与总状态
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.MeisterComputerInfoNoticeOpcode,
                            Client110AdvancedDungeonPackets.N2248MeisterComputerInfo(req.IsSuccess, securityLevel, 0, alertState)),
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)
                    ], token);
                    return new("Client110MeisterHackingHandled", $"success={req.IsSuccess}");
                }

                case Client110AdvancedDungeonPackets.MeisterPhase1SkipOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    // C2062 also originates in the native vehicle scene without a normal
                    // LocalDungeonState. Its state edge belongs to the shared challenge.
                    if (context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id == MeisterPhase2DungeonId)
                        return new("Client110MeisterSkipIgnored", "Already inside phase 2");
                    byte[] finishPhase1, info;
                    bool firstSkip;
                    ulong round;
                    lock (meisterState.SyncRoot)
                    {
                        if (meisterState.Active != ActiveKind.Meister || meisterState.MeisterState != 2
                            || meisterState.MeisterPhase is not (0 or 1))
                            return new("Client110MeisterSkipIgnored", "No active Meister challenge");
                        firstSkip = meisterState.MeisterPhase == 0;
                        round = meisterState.MeisterRound;
                        // Native 15e55a0 compares state before running the phase-0 cleanup.
                        // A direct (phase=1,state=2) repeats state 2 and leaves the vehicle UI alive.
                        finishPhase1 = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        meisterState.MeisterPhase = 1;
                        meisterState.MeisterState = 2;
                        meisterState.MeisterPhase1Completed = true;
                        if (firstSkip)
                        {
                            meisterState.MeisterSecurityLevel = 0;
                            meisterState.MeisterPhase2RewardGranted = false;
                        }
                        info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                    // 严禁在此处调用 sharedMeister.CloseAsync(sessionId)：
                    // 1) CloseAsync 走 playerReturn=false -> DepartOrdinaryAsync，会把队长单人踢出队伍与共享副本，
                    //    绕过 ProjectAsync 不下发回城包，并把队友留在 400001561 中；
                    // 2) 客户端收到 N2181(0,3) 后会拉起过场动画 0x642，约 3 秒后（播完/按 ESC）发 C1645(1)，
                    //    届时保持完整的 400001561 共享副本上下文由 C1645 统一走 sharedReturn(C42) 全队不拆队回城并推送 N2181(1,2)。
                    // Cleanup is synchronous in N2181. Neither C1989 nor C72 is guaranteed;
                    // publish the phase-2 entrance immediately after the cleanup notification.
                    // A retry repairs only its requester, never rewinds a teammate already in P2.
                    bool CanDeliverToPeer(GameSession peerSession)
                    {
                        lock (meisterState.SyncRoot)
                        {
                            return meisterState.MeisterRound == round && meisterState.Active == ActiveKind.Meister
                                && meisterState.MeisterPhase == 1 && meisterState.MeisterState == 2
                                && peerSession.Snapshot.Get<LocalDungeonState>()?.Definition?.Id != MeisterPhase2DungeonId;
                        }
                    }

                    var recipients = scope.OnlineMembers.Where(member =>
                        (firstSkip || member.Peer.Session == context.Session)
                        && member.Peer.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id != MeisterPhase2DungeonId).ToList();
                    await BroadcastNoticesAsync(scope with { OnlineMembers = recipients }, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, finishPhase1),
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)
                    ], token, peerDeliveryGuard: CanDeliverToPeer);
                    return new("Client110MeisterPhase1Skipped", "Skipped to phase 2 (400001392)");
                }

                // ---------------- 2. 毁坏的寂静城 ----------------
                case Client110AdvancedDungeonPackets.DcodStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        DcodDungeonId, "毁坏的寂静城", DcodMinFame, token))
                        return new("Client110DcodStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var dcodTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.DestroyedCastleOfDead, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(scope, context, packet, runtime,
                        "dcod", "毁坏的寂静城", 30,
                        dcodTickets.OptionalTickets, dcodTickets.FreeFatigueTickets, token,
                        priorityTickets: dcodTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110DcodStartRejected", "Entry fatigue/ticket unavailable");
                    var dcodState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = Guid.NewGuid();
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x141402f54..0x141402f95 实证：enterDeadlineTs 实为退图/团灭「恢复时间」惩罚截止 Unix 秒，正常作战必须为 0
                    lock (dcodState.SyncRoot)
                    {
                        dcodState.CancelStartCountdownLocked();
                        dcodState.Active = ActiveKind.Dcod;
                        dcodState.ActiveStartToken = runToken;
                        dcodState.DcodState = useCountdown ? 1 : 2;
                        dcodState.DcodStartedAtUnix = now;
                        dcodState.DcodDifficulty = partyDiff;
                        dcodState.DcodRewardGranted = false;
                        dcodState.DcodEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (IsEnhancedDcodTicket(ct.ConsumedTicketId))
                                dcodState.DcodEnhancedMembers.Add(ct.CharacterId);
                        }
                        Array.Clear(dcodState.DcodAttributes);
                        info1 = Client110AdvancedDungeonPackets.N2192DcodInfo(1, 0, 0, useCountdown ? countdownSec : 1800u, 0, 0, dcodState.DcodAttributes);
                        if (!useCountdown)
                            info2 = Client110AdvancedDungeonPackets.N2192DcodInfo(2, 0, 0, 1800, 0, 0, dcodState.DcodAttributes);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, DcodDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Dcod, DcodDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode,
                            (s, _) => Client110AdvancedDungeonPackets.N2192DcodInfo(2, 0, 0, 1800, 0, 0, s.DcodAttributes),
                            (s, t) => { s.DcodState = 2; s.DcodStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110DcodStarted", useCountdown ? $"Destroyed Castle of Dead countdown={runtime.StartCountdownMs}ms" : "Destroyed Castle of Dead started");
                }

                case Client110AdvancedDungeonPackets.DcodPickupAttributeOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2008(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var dcodState = scope.State;
                    byte[] info;
                    lock (dcodState.SyncRoot)
                    {
                        int slot = (int)(req.AttributeId % 5u);
                        dcodState.DcodAttributes[slot] = (byte)Math.Min(255, dcodState.DcodAttributes[slot] + 1);
                        uint remain = ComputeRemainingSeconds(dcodState.DcodStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(dcodState.DcodState, 0, 0, remain, req.Param, 0, dcodState.DcodAttributes);
                    }
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                    return new("Client110DcodAttributePicked", $"attr={req.AttributeId}");
                }

                case Client110AdvancedDungeonPackets.DcodUseAttributeOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2009(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var dcodState = scope.State;
                    byte[] info;
                    lock (dcodState.SyncRoot)
                    {
                        if (req.SlotIndex < dcodState.DcodAttributes.Length && dcodState.DcodAttributes[req.SlotIndex] > 0)
                            dcodState.DcodAttributes[req.SlotIndex]--;
                        uint remain = ComputeRemainingSeconds(dcodState.DcodStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(dcodState.DcodState, 0, 0, remain, 0, 0, dcodState.DcodAttributes);
                    }
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                    return new("Client110DcodAttributeUsed", $"slot={req.SlotIndex}");
                }

                // ---------------- 3. 贵族机要：暮色 ----------------
                case Client110AdvancedDungeonPackets.NoblesseSemiStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        NoblesseSemiDungeonId, "贵族机要：暮色", NoblesseSemiMinFame, token))
                        return new("Client110NoblesseSemiStartRejected", "Fame or weekly quota unavailable");
                    var semiState = scope.State;
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var semiTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.NoblesseCodeSemiRaid, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(
                        scope, context, packet, runtime, "noblesse-semi", "贵族机要：暮色", 30,
                        semiTickets.OptionalTickets, semiTickets.FreeFatigueTickets, token,
                        priorityTickets: semiTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110NoblesseSemiStartRejected", "Entry fatigue/ticket unavailable");

                    bool usedEnhanced = chargedTickets.Any(t =>
                        Client110EndgameEntryCostHelper.IsEnhancedNoblesseSemiTicket(t.ConsumedTicketId));
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = Guid.NewGuid();
                    byte[] info1;
                    byte[]? info2 = null;
                    lock (semiState.SyncRoot)
                    {
                        semiState.CancelStartCountdownLocked();
                        semiState.Active = ActiveKind.NoblesseSemi;
                        semiState.ActiveStartToken = runToken;
                        semiState.NoblesseSemiState = useCountdown ? 1 : 2;
                        semiState.NoblesseSemiStartedAtUnix = now;
                        semiState.NoblesseSemiDifficulty = partyDiff;
                        semiState.NoblesseSemiUsedEnhancedTicket = usedEnhanced;
                        semiState.NoblesseSemiEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (Client110EndgameEntryCostHelper.IsEnhancedNoblesseSemiTicket(ct.ConsumedTicketId))
                                semiState.NoblesseSemiEnhancedMembers.Add(ct.CharacterId);
                        }
                        semiState.NoblesseSemiEnteredDungeon = false;
                        semiState.NoblesseSemiRewardGranted = false;
                        semiState.NoblesseSemiVoltScriptedKill = false;
                        semiState.NoblesseSemiRunCounter++;
                        semiState.NoblesseSemiNodes.Clear();
                        semiState.NoblesseSemiNodes.AddRange(
                            CharacterState.BuildNoblesseSemiNodes(unchecked(now ^ (scope.StateKey * 2654435761u) ^ semiState.NoblesseSemiRunCounter)));
                        info1 = BuildNoblesseSemiInfo(semiState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildNoblesseSemiInfo(semiState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, NoblesseSemiDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.NoblesseSemi, NoblesseSemiDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode,
                            (s, t) => BuildNoblesseSemiInfo(s, stateOverride: 2, t),
                            (s, t) => { s.NoblesseSemiState = 2; s.NoblesseSemiStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110NoblesseSemiStarted", $"Noblesse Code Twilight started (enhanced={usedEnhanced})");
                }

                // ---------------- 4. 白云溪谷 ----------------
                case Client110AdvancedDungeonPackets.WhiteCloudValleyStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        WhiteCloudValleyDungeonId, "白云溪谷", WhiteCloudValleyMinFame, token))
                        return new("Client110WcvStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var wcvTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.WhiteCloudValley, partyDiff);
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "white-cloud-valley", "白云溪谷", 30,
                        wcvTickets.OptionalTickets,
                        wcvTickets.FreeFatigueTickets, token))
                        return new("Client110WcvStartRejected", "Entry fatigue/ticket unavailable");
                    var wcvState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = Guid.NewGuid();
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x1459845c5..0x1459845ff 实证：enterDeadlineTs 为恢复惩罚截止时间，正常作战必须为 0
                    lock (wcvState.SyncRoot)
                    {
                        wcvState.CancelStartCountdownLocked();
                        wcvState.Active = ActiveKind.WhiteCloudValley;
                        wcvState.ActiveStartToken = runToken;
                        wcvState.WcvState = useCountdown ? 1 : 2;
                        wcvState.WcvStartedAtUnix = now;
                        wcvState.WcvDifficulty = (sbyte)partyDiff;
                        wcvState.WcvProgressScore = 0;
                        wcvState.WcvMissionProgress = 0;
                        wcvState.WcvMissionCompleted = false;
                        wcvState.WcvRewardGranted = false;
                        var missionDef = WcvMissionDefs[(int)(unchecked(now ^ scope.StateKey) % 4u)];
                        wcvState.WcvMissionNo = missionDef.MissionNo;
                        wcvState.WcvMissionTarget = missionDef.TargetCount;
                        info1 = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(1, 0, 0, useCountdown ? countdownSec : 1800u, 0, 0, 0, difficulty: wcvState.WcvDifficulty);
                        if (!useCountdown)
                            info2 = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(2, 0, 0, 1800, 0, 0, 0, difficulty: wcvState.WcvDifficulty);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, WhiteCloudValleyDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.WhiteCloudValley, WhiteCloudValleyDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode,
                            (s, _) => Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(2, 0, 0, 1800, 0, 0, 0, difficulty: s.WcvDifficulty),
                            (s, t) => { s.WcvState = 2; s.WcvStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110WcvStarted", useCountdown ? $"White Cloud Valley countdown={runtime.StartCountdownMs}ms" : "White Cloud Valley started");
                }

                case Client110AdvancedDungeonPackets.WhiteCloudValleyDieMonsterOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2130(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var wcvState = scope.State;
                    byte[] info;
                    byte[] mission;
                    uint score;
                    lock (wcvState.SyncRoot)
                    {
                        uint kills = 0;
                        foreach (var e in req.Entries)
                            kills += e.KillCount;
                        uint maxScore = ResolveWcvMaxScore(wcvState.WcvDifficulty);
                        wcvState.WcvMissionProgress += kills;
                        bool justCompleted = !wcvState.WcvMissionCompleted && wcvState.WcvMissionProgress >= wcvState.WcvMissionTarget;
                        if (justCompleted)
                            wcvState.WcvMissionCompleted = true;
                        uint delta = kills * 10u + (justCompleted ? 50u : 0u);
                        wcvState.WcvProgressScore = Math.Min(maxScore, wcvState.WcvProgressScore + delta);
                        score = wcvState.WcvProgressScore;
                        uint remain = ComputeRemainingSeconds(wcvState.WcvStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(
                            wcvState.WcvState, 0, 0, remain, wcvState.WcvProgressScore, 0, 0,
                            progressGauge: wcvState.WcvProgressScore, difficulty: wcvState.WcvDifficulty);
                        uint mState = wcvState.WcvMissionCompleted ? 2u : 1u;
                        Client110WcvMissionRewardSlot slot0 = wcvState.WcvMissionCompleted
                            ? new Client110WcvMissionRewardSlot(1, SeonThinMistItemId, 5u)
                            : default;
                        mission = Client110AdvancedDungeonPackets.N2423WhiteCloudValleyMission(
                            missionNo: wcvState.WcvMissionNo,
                            missionState: mState,
                            currentProgress: Math.Min(wcvState.WcvMissionProgress, wcvState.WcvMissionTarget),
                            slot0: slot0);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info),
                        (Client110AdvancedDungeonPackets.WhiteCloudValleyMissionNoticeOpcode, mission)
                    ], token);
                    return new("Client110WcvKillReported", $"score={score}");
                }

                // ---------------- 5. 索利达里斯 ----------------
                case Client110AdvancedDungeonPackets.SolidarisStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        SolidarisDungeonId, "索利达里斯", SolidarisMinFame, token))
                        return new("Client110SolidarisStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var solTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.Solidaris, partyDiff);
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "solidaris", "索利达里斯", 30,
                        solTickets.OptionalTickets,
                        solTickets.FreeFatigueTickets, token))
                        return new("Client110SolidarisStartRejected", "Entry fatigue/ticket unavailable");
                    var solState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = Guid.NewGuid();
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x140e702de..0x140e7032f 实证：enterDeadlineTs 为恢复惩罚截止时间，正常作战必须为 0
                    lock (solState.SyncRoot)
                    {
                        solState.CancelStartCountdownLocked();
                        solState.Active = ActiveKind.Solidaris;
                        solState.ActiveStartToken = runToken;
                        solState.SolidarisState = useCountdown ? 1 : 2;
                        solState.SolidarisStartedAtUnix = now;
                        solState.SolidarisDifficulty = partyDiff;
                        solState.SolidarisCurrentX = 0;
                        solState.SolidarisCurrentY = 0;
                        solState.SolidarisRewardGranted = false;
                        solState.SolidarisNodes.Clear();
                        solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(partyDiff));
                        Array.Clear(solState.SolidarisBuffLevels);
                        info1 = BuildSolidarisInfoLocked(solState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildSolidarisInfoLocked(solState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, SolidarisDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Solidaris, SolidarisDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode,
                            (s, t) => BuildSolidarisInfoLocked(s, stateOverride: 2, t),
                            (s, t) => { s.SolidarisState = 2; s.SolidarisStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110SolidarisStarted", useCountdown ? $"Solidaris countdown={runtime.StartCountdownMs}ms" : "Solidaris started");
                }

                case Client110AdvancedDungeonPackets.SolidarisUseBuffOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2132(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var solState = scope.State;
                    byte[] info;
                    lock (solState.SyncRoot)
                    {
                        // PVF solidaris.cos [max buff level] 3：单槽飞空艇 Buff 上限 3 级
                        if (req.BuffIndex < solState.SolidarisBuffLevels.Length && solState.SolidarisBuffLevels[req.BuffIndex] < 3u)
                            solState.SolidarisBuffLevels[req.BuffIndex]++;
                        if (solState.SolidarisNodes.Count == 0)
                            solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(solState.SolidarisDifficulty));
                        info = BuildSolidarisInfoLocked(solState, null, now);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110AdvancedDungeonPackets.Ack2132Success(req.BuffIndex), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info)], token);
                    return new("Client110SolidarisBuffUsed", $"buff={req.BuffIndex}");
                }

                // ---------------- 5b. 未知之森 (ch87) ----------------
                case Client110AdvancedDungeonPackets.UnknownForestStartOpcode:
                    return await HandleUnknownForestStartAsync(packet, context, charId, runtime, now, token);

                // ---------------- 6. 代号：盖波加 (ch88) ----------------
                case Client110AdvancedDungeonPackets.GaeBolgStartOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    if (FindGaeBolgFameFailure(scope) is { } failed)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                            BuildStartFailureAck(packet.Opcode, 4, failed.PartySlot), token);
                        return await AnnounceGaeBolgFameFailureAsync(context, packet.Sequence, failed.PartySlot, token);
                    }
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        GaeBolgStageDungeonIds[0], "代号：盖波加", 0, token))
                        return new("Client110GaeBolgStartRejected", "Weekly quota unavailable");
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "gaebolg", "代号：盖波加", 30,
                        default, default, token))
                        return new("Client110GaeBolgStartRejected", "Entry fatigue unavailable");
                    var gbState = scope.State;
                    lock (gbState.SyncRoot)
                    {
                        gbState.ResetGaeBolgLocked();
                        gbState.Active = ActiveKind.GaeBolg;
                        gbState.GaeBolgStage = 0;
                        // DNF.exe 0xa93650 -> 0xa958f0 / 0xa8f556 实证：state=6 + currentDifficulty=4 自动拉起 C2098(action=1) 难度选择弹窗
                        gbState.GaeBolgState = 6;
                        gbState.GaeBolgSubState = 0;
                        gbState.GaeBolgDifficulty = GaeBolgUnselectedDifficulty;
                        gbState.GaeBolgStartedAtUnix = now;
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, GaeBolgStageDungeonIds[0], isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgStarted", "CodeName GaeBolg stage 0 awaiting difficulty selection");
                }

                case Client110AdvancedDungeonPackets.GaeBolgDifficultySelectOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2098(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = scope.State;
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    int activeStageIdx = currentRun is { Phase: LocalDungeonPhase.Ready, Definition: { } curDef }
                        ? Array.IndexOf(GaeBolgStageDungeonIds, curDef.Id)
                        : -1;

                    byte[] ack;
                    bool shouldBroadcastInfo = true;
                    uint chosenDifficulty;
                    int effectiveStage;
                    lock (gbState.SyncRoot)
                    {
                        if (req.Action == 2 && gbState.GaeBolgStage < 0)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = activeStageIdx >= 0 ? activeStageIdx : 0;
                            gbState.GaeBolgState = activeStageIdx >= 0 ? 2 : 6;
                            gbState.GaeBolgStartedAtUnix = now;
                        }

                        bool inElevatorReselect = activeStageIdx is >= 0 and <= GaeBolgLastReselectableStage;
                        int targetStage = inElevatorReselect
                            ? Math.Min(activeStageIdx + 1, 3)
                            : Math.Clamp(gbState.GaeBolgStage, 0, 3);
                        effectiveStage = inElevatorReselect ? activeStageIdx : targetStage;

                        if (req.Action == 2)
                        {
                            // DNF.exe 0xa9cef0 / 0xa94a40 实证：action=2 仅确认保存所选难度、刷新安全装置并关闭难度窗 (isConfirmed=1)；
                            // 绝不在此提前强制切图，电梯跨区推进由玩家选完支援卡后踩传送光柱触发 C2061 执行。
                            uint fallbackDiff = gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty ? gbState.GaeBolgDifficulty : 0u;
                            uint previousDiff = gbState.GaeBolgDifficulty;
                            chosenDifficulty = req.Value is >= 0 and <= 3 ? (uint)req.Value : fallbackDiff;

                            bool changesDifficulty = chosenDifficulty != previousDiff;
                            bool initialSelection = activeStageIdx < 0 && gbState.GaeBolgState == 6;
                            if (activeStageIdx > GaeBolgLastReselectableStage
                                || (changesDifficulty && !initialSelection
                                    && (!inElevatorReselect || gbState.GaeBolgRetryCount >= GaeBolgMaxDifficultyReselectCount)))
                            {
                                ack = Client110LegionPreBakalPackets.WrapClass1AckFailure(4);
                                shouldBroadcastInfo = false;
                            }
                            else
                            {
                                if (inElevatorReselect && changesDifficulty && previousDiff < GaeBolgUnselectedDifficulty)
                                    gbState.GaeBolgRetryCount++;

                                gbState.Active = ActiveKind.GaeBolg;
                                gbState.GaeBolgDifficulty = chosenDifficulty;
                                gbState.GaeBolgState = 2;
                                gbState.GaeBolgSubState = 0;
                                if (gbState.GaeBolgStartedAtUnix == 0)
                                    gbState.GaeBolgStartedAtUnix = now;
                                if (gbState.GaeBolgStageDiffs[targetStage] != chosenDifficulty
                                    || gbState.GaeBolgSecurityDevices12[targetStage * 3] < 0)
                                {
                                    gbState.GaeBolgStageDiffs[targetStage] = chosenDifficulty;
                                    AssignGaeBolgStageSecurityDevicesLocked(gbState, targetStage, chosenDifficulty, now ^ charId);
                                }
                                ack = Client110AdvancedDungeonPackets.Ack2098Success(
                                    req.Action, (short)effectiveStage, (short)chosenDifficulty, isConfirmed: 1);
                            }
                        }
                        else
                        {
                            // action=1 (初始开窗) / action=4 (电梯变更开窗) / action=3 (高亮预览)：
                            // 脱壳 DNF.exe 0xa9cef0..0xa9cfc8 实证：isConfirmed=0 保持弹窗打开，paramB(+13)=30 写入 [mgr+0x44] 倒计时秒数。
                            chosenDifficulty = req.Value is >= 0 and <= 3 ? (uint)req.Value : gbState.GaeBolgDifficulty;
                            bool reselectBlocked = req.Action == 4
                                && (gbState.GaeBolgRetryCount >= GaeBolgMaxDifficultyReselectCount || activeStageIdx > GaeBolgLastReselectableStage);
                            ack = Client110AdvancedDungeonPackets.Ack2098Success(
                                req.Action,
                                (short)effectiveStage,
                                (short)(chosenDifficulty < GaeBolgUnselectedDifficulty ? chosenDifficulty : 0u),
                                isConfirmed: reselectBlocked ? (byte)1 : (byte)0,
                                paramA: 0,
                                paramB: reselectBlocked ? 0u : GaeBolgSelectionTimerSec);
                        }
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, ack, token);
                    if (!shouldBroadcastInfo)
                        return new("Client110GaeBolgDifficultyRejected", $"action={req.Action},stage={effectiveStage},diff={chosenDifficulty}");
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgDifficultySelected",
                        $"action={req.Action},stage={effectiveStage},diff={chosenDifficulty}");
                }

                case Client110AdvancedDungeonPackets.GaeBolgAdviceSelectOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2099(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = scope.State;
                    int partySlot = Math.Clamp(scope.SenderSlot, 0, 3);
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    int activeStageIdx = currentRun is { Phase: LocalDungeonPhase.Ready, Definition: { } curDef }
                        ? Array.IndexOf(GaeBolgStageDungeonIds, curDef.Id)
                        : -1;

                    byte[] ack;
                    int slot;
                    uint selectedIdx;
                    uint chosenCardId = 0;
                    lock (gbState.SyncRoot)
                    {
                        if (gbState.GaeBolgStage < 0)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = activeStageIdx >= 0 ? activeStageIdx : 0;
                            gbState.GaeBolgState = 2;
                            gbState.GaeBolgDifficulty = 0;
                            gbState.GaeBolgStartedAtUnix = now;
                        }

                        slot = activeStageIdx is >= 0 and <= 2
                            ? activeStageIdx
                            : Math.Clamp(gbState.GaeBolgStage, 0, 2);
                        EnsureGaeBolgAdviceCandidatesLocked(gbState, partySlot, slot, now ^ charId ^ (uint)(slot * 997 + partySlot * 31));
                        int candBase = partySlot * 3;
                        ReadOnlySpan<uint> memberCandidates = gbState.GaeBolgAdviceCandidates.AsSpan(candBase, 3);

                        // DNF.exe 0xa9d010 -> 0xa94d40/0xa94400 实证：
                        // action=1 打开支援列表 (flag=0, paramB=30s 倒计时)
                        // action=2 切换高亮预选卡 (flag=0, paramB=30s，不落库不关窗)
                        // action=3 点击确认提交支援卡 (flag=1, paramB=0，落库至 memberAdviceIds[partySlot][slot] 并关窗激活支援效果)
                        if (req.Action == 3)
                        {
                            selectedIdx = req.Value is >= 0 and < 3 ? (uint)req.Value : gbState.GaeBolgAdviceHighlightedIndices[partySlot];
                            gbState.GaeBolgAdviceHighlightedIndices[partySlot] = selectedIdx;
                            chosenCardId = memberCandidates[(int)selectedIdx];
                            gbState.GaeBolgMemberAdviceIds12[partySlot * 3 + slot] = (int)chosenCardId;
                            ack = Client110AdvancedDungeonPackets.Ack2099Success(
                                req.Action,
                                memberCandidates,
                                selectedIdx,
                                flag: 1,
                                paramA: 0,
                                paramB: 0);
                        }
                        else
                        {
                            selectedIdx = req.Action == 2 && req.Value is >= 0 and < 3
                                ? (uint)req.Value
                                : (req.Action == 1 ? 0u : gbState.GaeBolgAdviceHighlightedIndices[partySlot]);
                            gbState.GaeBolgAdviceHighlightedIndices[partySlot] = selectedIdx;
                            ack = Client110AdvancedDungeonPackets.Ack2099Success(
                                req.Action,
                                memberCandidates,
                                selectedIdx,
                                flag: 0,
                                paramA: 0,
                                paramB: GaeBolgSelectionTimerSec);
                        }
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, ack, token);
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgAdviceSelected",
                        $"action={req.Action},partySlot={partySlot},slot={slot},idx={selectedIdx},card={chosenCardId}");
                }

                // ---------------- 7. 共用半团本投票 ----------------
                case Client110AdvancedDungeonPackets.SemiRaidVoteOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1991(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var voteState = scope.State;

                    if (scope.OnlineMembers.Count < 2)
                    {
                        uint voteResult = req.Agree != 0 ? 1u : 2u; // 1=通过, 2=拒绝
                        uint[] memberVotes = [voteResult, 0, 0, 0, 0, 0, 0, 0];
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode, packet.Sequence,
                            Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(voteResult, memberVotes), token);

                        // 若同意放弃投票 (voteType == 1 && agree == 1)，立即执行半团本重置
                        if (req.Agree != 0 && req.VoteType == 1)
                            await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, voteState, now, token);

                        return new("Client110SemiRaidVoteProcessed", $"agree={req.Agree},type={req.VoteType}");
                    }

                    int slot = Math.Clamp(scope.SenderSlot, 0, 7);
                    uint memberVote = req.Agree != 0 ? 1u : 2u;
                    var notices = new List<(ushort Opcode, byte[] Body)>(2);
                    bool shouldReset = false;

                    lock (voteState.SyncRoot)
                    {
                        bool startedNow = !voteState.MeisterVoteActive || voteState.MeisterVoteType != req.VoteType;
                        if (startedNow)
                        {
                            voteState.ResetMeisterVoteLocked();
                            voteState.MeisterVoteActive = true;
                            voteState.MeisterVoteType = req.VoteType;
                        }

                        voteState.MeisterVoteVotes[slot] = memberVote;
                        uint[] snapshotVotes = (uint[])voteState.MeisterVoteVotes.Clone();

                        if (req.Agree == 0)
                        {
                            voteState.ResetMeisterVoteLocked();
                            notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(2u, snapshotVotes)));
                        }
                        else
                        {
                            bool allAgreed = true;
                            for (int i = 0; i < scope.OnlineMembers.Count; i++)
                            {
                                int memberSlot = Math.Clamp(scope.OnlineMembers[i].PartySlot, 0, 7);
                                if (voteState.MeisterVoteVotes[memberSlot] != 1u)
                                {
                                    allAgreed = false;
                                    break;
                                }
                            }

                            if (allAgreed)
                            {
                                uint passedVoteType = voteState.MeisterVoteType;
                                voteState.ResetMeisterVoteLocked();
                                notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(1u, snapshotVotes)));
                                shouldReset = passedVoteType == 1;
                            }
                            else
                            {
                                if (startedNow)
                                {
                                    notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteStartNoticeOpcode,
                                        Client110AdvancedDungeonPackets.N2182SemiRaidVoteStart(req.VoteType)));
                                }
                                notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(0u, snapshotVotes)));
                            }
                        }
                    }

                    await BroadcastNoticesAsync(scope, context, packet.Sequence, notices, token);
                    if (shouldReset)
                        await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, voteState, now, token);

                    return new("Client110SemiRaidVoteProcessed", $"agree={req.Agree},type={req.VoteType},slot={slot}");
                }

                default:
                    throw new ProtocolException($"Unsupported Client110AdvancedDungeon opcode {packet.Opcode}");
            }
        }
    }

    private sealed class WrappedHandler(IFrameHandler inner, RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint charId = ResolveCharacterId(context);

            // C1735 SEMIRAID_FAIL：仅在当前角色或小队有活跃 M1 半团本/盖波加状态时介入，否则透传给 100 级洞察之眼等模块。
            if (packet.Opcode == Client110AdvancedDungeonPackets.SemiRaidFailOpcode)
            {
                if (charId != 0)
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    CharacterState? activeState = null;
                    lock (scope.State.SyncRoot)
                    {
                        if (scope.State.Active != ActiveKind.None)
                            activeState = scope.State;
                    }
                    if (activeState is null
                        && runtime.Characters.TryGetValue(charId, out var ownActive)
                        && !ReferenceEquals(ownActive, scope.State))
                    {
                        lock (ownActive.SyncRoot)
                        {
                            if (ownActive.Active != ActiveKind.None)
                                activeState = ownActive;
                        }
                    }

                    if (activeState is not null)
                    {
                        await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, activeState, runtime.NowUnix(), token);
                        return new("Client110SemiRaidAborted", "Active M1 semi-raid aborted");
                    }
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // 记录退图前的副本 ID，用于判定结算完成后的阶段推进
            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint beforeDungeonId = beforeRun?.Definition?.Id ?? 0u;
            bool wasCleared = beforeRun?.DungeonCleared == true;

            // C1645 PARTY_MOVIE_SKIP：
            // 1) 机械七战神 1 阶段 (400001561)：DNF.exe 0x15e5955 收到 N2181(phase=0,state=3) 后打开全屏过场窗 0x642 并将本地阶段写 5（不自动发 C72），
            //    过场结束/跳过发 C1645 时必须先广播 N1660(0B, 0x39a8f70->0x37d9b50) 关掉电影窗，再安全送单人/全队回城镇并补推 N2181(phase=1,state=2) 切换 Gate 323 -> 400001392！
            // 2) 盖波加 F4 胜利态：送全队回等候区展示 0x22e 结算面板；
            // 3) 其余 100% 透传（含开战/100级洞察等）。
            if (packet.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipOpcode && charId != 0)
            {
                if (beforeDungeonId == MeisterPhase1DungeonId)
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    uint skipNow = runtime.NowUnix();
                    bool shouldExitPhase1;
                    byte[] phase2Info;
                    lock (meisterState.SyncRoot)
                    {
                        shouldExitPhase1 = meisterState.Active == ActiveKind.Meister
                            && !meisterState.MeisterPhase1Exited
                            && (meisterState.MeisterPhase == 1 || meisterState.MeisterPhase1Completed || wasCleared);
                        if (shouldExitPhase1)
                        {
                            if (context.SharedDungeonHandler is null && runtime.PartyDungeons?.Contains(context.Session.Id) == true)
                                return new("Client110MeisterMovieSkipDeferred", "Shared phase 1 return is unavailable");
                            meisterState.MeisterPhase = 1;
                            meisterState.MeisterState = 2;
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterPhase1Exited = true;
                        }
                        phase2Info = BuildMeisterInfo(meisterState, stateOverride: 2, skipNow);
                    }
                    if (shouldExitPhase1)
                    {
                        // 先发 N1660(0B) 立即关闭客户端 0x642/0x692 全屏过场动画窗
                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);

                        bool sharedReturned = false;
                        if (beforeRun is { SharedPartyGeneration: var gen } && gen != Guid.Empty
                            && context.SharedDungeonHandler is { } sharedReturn)
                        {
                            var returnPacket = packet with { Opcode = 42, Body = [] };
                            var returned = await sharedReturn(returnPacket, context with
                            {
                                SharedMovieReturn = new(beforeRun.RunId, beforeDungeonId)
                            }, token);
                            sharedReturned = returned?.Outcome is "LocalPartyDungeonClosed" or "LocalPartyDungeonCloseReplay";
                            if (returned is not null && !sharedReturned) return returned;
                        }
                        if (!sharedReturned)
                        {
                            // A disbanded party can leave its generation on the character until the movie ends.
                            if (runtime.PartyDungeons?.Contains(context.Session.Id) == true)
                                return new("Client110MeisterMovieSkipDeferred", "Shared phase 1 is still active");
                            await ReturnMeisterPhase1MembersToTownAsync(meisterScope, context, packet.Sequence, token);
                        }

                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, phase2Info)], token);
                        return new("Client110MeisterPhase1MovieSkipped", "Closed phase-1 movie (N1660) and returned to town for phase 2");
                    }
                }

                bool inGaeBolgContext = ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId
                    || beforeDungeonId == GaeBolgStageDungeonIds[3];
                if (inGaeBolgContext)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool handleGaeBolgMovieSkip;
                    lock (gbState.SyncRoot)
                        handleGaeBolgMovieSkip = gbState.GaeBolgF4Cleared && gbState.GaeBolgState is 3 or 5;
                    if (handleGaeBolgMovieSkip)
                    {
                        // 先广播 N1660(0B) 立即关闭 0x642 全屏胜利动画窗，再执行回等候区
                        await BroadcastNoticesAsync(gbScope, context, packet.Sequence,
                            [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);
                        if (beforeRun is { SharedPartyGeneration: var generation } && generation != Guid.Empty)
                        {
                            if (!wasCleared || beforeDungeonId != GaeBolgStageDungeonIds[3]
                                || context.SharedDungeonHandler is not { } sharedReturn)
                                return new("Client110GaeBolgMovieSkipDeferred", "No cleared shared F4 is available to return");

                            // C1645 and C42 both have no ACK. Reuse C42's shared return and town projection.
                            var returnPacket = packet with { Opcode = 42, Body = [] };
                            var returned = await sharedReturn(returnPacket, context with
                            {
                                SharedMovieReturn = new(beforeRun.RunId, beforeDungeonId)
                            }, token);
                            if (returned?.Outcome is "LocalPartyDungeonClosed" or "LocalPartyDungeonCloseReplay")
                            {
                                await HandleGaeBolgExitAsync(gbScope, context, packet.Sequence, beforeDungeonId,
                                    wasCleared, runtime, runtime.NowUnix(), token);
                                await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, runtime.GetOrCreate(charId), runtime, token);
                                return new("Client110GaeBolgMovieSkipped", "Returned shared F4 to the waiting area with state=5");
                            }
                            if (returned is not null)
                                return returned;
                            // 若共享队伍已解散导致 sharedReturn 返回 null，则安全回退到单人/等候区收尾，防止永久滞留 F4。
                        }
                        await ReturnPartyToGaeBolgWaitingAreaAsync(gbScope, context, packet.Sequence, runtime, runtime.NowUnix(), token);
                        return new("Client110GaeBolgMovieSkipped", "Returned to GaeBolg waiting area with state=5");
                    }
                }

                // 其余所有 M1 高级地下城（机械七战神 2 阶段 / 贵族机要：暮色 / 白云溪谷 / 索利达里斯 / 寂静城 / 未知之森）：
                // 通关播 0x642 全屏过场动画期间按 ESC 跳过发 C1645(1)，统一向单人/全队广播 N1660(0B) 秒关过场电影窗。
                if (IsM1AdvancedDungeon(beforeDungeonId)
                    && Client110LegionPreBakalPackets.ReadC1645(packet.Body).SkipFlag != 0)
                {
                    var advScope = runtime.ResolveMeisterScope(context, charId);
                    await BroadcastNoticesAsync(advScope, context, packet.Sequence,
                        [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);
                    return new("Client110AdvancedMovieSkipped", $"Closed 0x642 movie (N1660) for dungeon {beforeDungeonId}");
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // C2061 DUNGEON_DIRECT_MOVE：仅在频道 88 或盖波加副本语境拦截（F1~F3 电梯跨区传送门），其余 100% 透传（零影响巴卡尔）。
            if (packet.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode && charId != 0)
            {
                var req = Client110BakalRaidPackets.ReadDungeonDirectMove(packet.Body);
                uint reqDungeonId = req.DungeonId > 0 ? (uint)req.DungeonId : 0u;
                bool isGaeBolgDirectMove = ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId
                    || Array.IndexOf(GaeBolgStageDungeonIds, reqDungeonId) >= 0
                    || Array.IndexOf(GaeBolgStageDungeonIds, beforeDungeonId) >= 0;
                if (isGaeBolgDirectMove)
                {
                    return await HandleGaeBolgDirectMoveAsync(
                        packet,
                        req,
                        context,
                        charId,
                        runtime,
                        token);
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // 频道 88 等候区/续战 C15/C16：自动将入口 100003322 重映射到当前作战阶段 F1..F4，
            // 并按双端一致规则映射 F4 3/4 阶段 Maze 1 难度，杜绝重回第 1 区打转或进错迷宫。
            WirePacket effectivePacket = packet;
            if (packet.Opcode is 15 or 16 && charId != 0 && ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
            {
                var gbScope = runtime.ResolveMeisterScope(context, charId);
                if (packet.Opcode == 16 && packet.Body.Length is 21 or 25
                    && GaeBolgStageDungeonIds.Contains(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body))
                    && FindGaeBolgFameFailure(gbScope) is { } failed)
                {
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110DungeonPackets.EnterRejected(4, (byte)failed.PartySlot), token);
                    return await AnnounceGaeBolgFameFailureAsync(context, packet.Sequence, failed.PartySlot, token);
                }
                effectivePacket = TryRewriteGaeBolgEntryPacket(packet, gbScope.State, runtime.NowUnix(), charId);
            }

            // 全部高级地下城 C16 入口统一守卫：
            // 1) 真实会话中须先走对应 Start 包激活半团本资格，防止绕过扣疲劳/门票/周次免费进图；
            // 2) 未知之森 (100003392/100003393) 分本名望校验；
            // 3) 3 难度高级本将难度钳位在 0..2（普通/冒险/勇士）。
            var (c16Allowed, guardedPacket, c16Rejection) = await CheckAdvancedC16EntryGuardAsync(
                effectivePacket, context, charId, runtime, token);
            if (!c16Allowed)
                return c16Rejection!;
            effectivePacket = guardedPacket;

            var beforePartyRoster = effectivePacket.Opcode is 13 or 14 && charId != 0
                ? runtime.Parties?.ForCharacter(charId)
                : null;

            RouteResult? sharedResult = context.SharedDungeonHandler is { } shared
                && effectivePacket.Opcode is 15 or 16 or 42 or 45 or 72
                ? await shared(effectivePacket, context, token)
                : null;
            RouteResult result = sharedResult ?? await inner.HandleAsync(effectivePacket, context, token);

            if (charId == 0)
                return result;

            var state = runtime.GetOrCreate(charId);
            uint now = runtime.NowUnix();

            // 0. 通过 C16 进入各高级本时同步记录实际副本难度与入图状态
            if (packet.Opcode == 16)
            {
                var enteredRun = context.Session.Snapshot.Get<LocalDungeonState>();
                if (enteredRun?.Definition is { } enteredDef)
                {
                    if (enteredDef.Id == DcodDungeonId)
                    {
                        var dcodScope = runtime.ResolveMeisterScope(context, charId);
                        lock (dcodScope.State.SyncRoot)
                            dcodScope.State.DcodDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                    }
                    else if (enteredDef.Id == WhiteCloudValleyDungeonId)
                    {
                        var wcvScope = runtime.ResolveMeisterScope(context, charId);
                        lock (wcvScope.State.SyncRoot)
                            wcvScope.State.WcvDifficulty = (sbyte)Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                    }
                    else if (enteredDef.Id == SolidarisDungeonId)
                    {
                        var solScope = runtime.ResolveMeisterScope(context, charId);
                        var solState = solScope.State;
                        byte[]? solNotice = null;
                        lock (solState.SyncRoot)
                        {
                            solState.SolidarisDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                            solState.SolidarisCurrentX = enteredRun.Room?.X ?? 0;
                            solState.SolidarisCurrentY = enteredRun.Room?.Y ?? 0;
                            solState.SolidarisNodes.Clear();
                            solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(solState.SolidarisDifficulty));
                            solNotice = BuildSolidarisInfoLocked(solState, stateOverride: 2, now);
                        }
                        if (solNotice is not null)
                        {
                            await BroadcastNoticesAsync(solScope, context, packet.Sequence,
                                [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, solNotice)], token);
                        }
                    }
                    else if (enteredDef.Id is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                    {
                        var ufScope = runtime.ResolveMeisterScope(context, charId);
                        lock (ufScope.State.SyncRoot)
                            ufScope.State.UnknownForestDungeonId = enteredDef.Id;
                    }
                    if (enteredDef.Id == NoblesseSemiDungeonId)
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        var semiState = semiScope.State;
                        lock (semiState.SyncRoot)
                        {
                            semiState.NoblesseSemiEnteredDungeon = true;
                            semiState.NoblesseSemiDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                            if (semiState.Active != ActiveKind.NoblesseSemi)
                            {
                                semiState.Active = ActiveKind.NoblesseSemi;
                                semiState.NoblesseSemiState = 2;
                                if (semiState.NoblesseSemiStartedAtUnix == 0)
                                    semiState.NoblesseSemiStartedAtUnix = now;
                            }
                        }
                    }

                    int enteredStage = Array.IndexOf(GaeBolgStageDungeonIds, enteredDef.Id);
                    if (enteredStage >= 0)
                    {
                        var gbScope = runtime.ResolveMeisterScope(context, charId);
                        var gbState = gbScope.State;
                        bool shouldSyncInfo = false;
                        lock (gbState.SyncRoot)
                        {
                            if (gbState.Active != ActiveKind.GaeBolg
                                || gbState.GaeBolgStage != enteredStage
                                || gbState.GaeBolgState != 2
                                || gbState.GaeBolgStageCleared)
                            {
                                gbState.Active = ActiveKind.GaeBolg;
                                gbState.GaeBolgStage = enteredStage;
                                gbState.GaeBolgState = 2;
                                gbState.GaeBolgSubState = 0;
                                gbState.GaeBolgStageCleared = false;
                                if (gbState.GaeBolgStartedAtUnix == 0)
                                    gbState.GaeBolgStartedAtUnix = now;
                                if (gbState.GaeBolgDifficulty >= GaeBolgUnselectedDifficulty)
                                {
                                    uint fallbackDiff = enteredStage == 3 && enteredDef.MazeIndex == 1
                                        ? 3u
                                        : Math.Min((uint)enteredDef.Difficulty, 3u);
                                    gbState.GaeBolgDifficulty = fallbackDiff;
                                }
                                if (gbState.GaeBolgStageDiffs[enteredStage] >= GaeBolgUnselectedStageDifficulty
                                    || gbState.GaeBolgSecurityDevices12[enteredStage * 3] < 0)
                                {
                                    gbState.GaeBolgStageDiffs[enteredStage] = gbState.GaeBolgDifficulty;
                                    AssignGaeBolgStageSecurityDevicesLocked(gbState, enteredStage, gbState.GaeBolgDifficulty, now ^ charId);
                                }
                                shouldSyncInfo = true;
                            }
                        }
                        if (shouldSyncInfo)
                            await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                    }
                }
                return result;
            }

            // 0b. 频道 88 建队 (C12) / 离队 (C13) / 踢人 (C14)：
            // - 若角色尚停留在 F4 通关结算态 (state=5)，立即复位为 state=7 允许无限制重开下一轮；
            // - 若活跃半团本队伍减员或最后 1 人离队解散，为离队者解锁客户端半团本 UI，并为幸存者自动重算未决 C1991 投票。
            if (packet.Opcode is 12 or 13 or 14)
            {
                if (packet.Opcode is 13 or 14 && beforePartyRoster is not null)
                {
                    await ReconcilePartyDepartureCoreAsync(runtime, beforePartyRoster, context, packet.Sequence, now, token);
                }

                if (packet.Opcode is 12 or 13 && ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool wasReset = false;
                    byte[]? resetInfo = null;
                    lock (gbState.SyncRoot)
                    {
                        if (gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.None;
                            resetInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                            wasReset = true;
                        }
                    }
                    if (!ReferenceEquals(state, gbState))
                    {
                        lock (state.SyncRoot)
                        {
                            if (state.GaeBolgF4Cleared && state.GaeBolgState == 5)
                            {
                                state.ResetGaeBolgLocked();
                                state.Active = ActiveKind.None;
                                if (!wasReset)
                                {
                                    resetInfo = BuildGaeBolgInfo(state, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                                    wasReset = true;
                                }
                            }
                        }
                    }
                    if (wasReset && resetInfo is not null)
                    {
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, packet.Sequence, resetInfo, token);
                        await Client110DungeonModule.ProjectSpecialRewards110Async(context, packet.Sequence, token);
                    }
                }
                await SyncUnknownForestTownStateAsync(context, packet, charId, runtime, now, token);
                return result;
            }

            // 1. 进频道 88（代号：盖波加）或进城镇 174（均衡仲裁者）同步 UI 初始状态
            if (packet.Opcode is 4 or 35 or 36 or 120 or 143)
            {
                if (ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    ushort currentArea = ResolveCurrentArea(context);
                    bool shouldResetFinishedState = packet.Opcode == 4
                        || (packet.Opcode == 36 && currentArea != 2);
                    byte[] gbInfo;
                    byte[]? townReplayN2362 = null;
                    bool shouldRefreshUnlimitedCounts = false;
                    lock (gbState.SyncRoot)
                    {
                        // F4 通关回等候区 (Town 170 Area 2) 需保活 state=5 展示 0x22e 结算面板；
                        // 一旦玩家离开等候区 (C36 切至非 Area 2) 或重新选角进频道 (C4)，立即复位为 state=7 允许无限开下一轮。
                        if (shouldResetFinishedState && gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.None;
                            shouldRefreshUnlimitedCounts = true;
                        }
                        gbInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                        // DNF.exe 0xa9d1a0 -> 0xa94db0 -> 0xa8ac70(ui_0x22e, 4) 实证：
                        // 仅当城镇等候区 0x22e 创建后收到 N2362 才切换至 mode=4 翻牌奖励页；
                        // 落地 C35/C120/C143 时为每名成员补推一次 N2362，避免切城销毁副本 UI 后无翻牌。
                        if (packet.Opcode is 35 or 120 or 143
                            && gbState.GaeBolgF4Cleared
                            && gbState.GaeBolgState == 5
                            && gbState.LastGaeBolgRewardNotice is { } cachedReward
                            && gbState.GaeBolgTownRewardPushedChars.Add(charId))
                        {
                            townReplayN2362 = cachedReward;
                            shouldRefreshUnlimitedCounts = true;
                        }
                    }
                    await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, packet.Sequence, gbInfo, token);
                    if (townReplayN2362 is not null)
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, packet.Sequence, townReplayN2362, token);
                    if (shouldRefreshUnlimitedCounts)
                        await Client110DungeonModule.ProjectSpecialRewards110Async(context, packet.Sequence, token);
                }

                // C120/C143 已由 Client110EntrySyncPipeline 无条件从持久化角色资料下发 N2441；
                // 这里在 C4/C35/C36 进入城镇 174 时按持久化值兜底补同步一次，避免重复发包或跨城丢步。
                if (packet.Opcode is 4 or 35 or 36
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is { Town: 174 } selected)
                {
                    uint gauge = checked((uint)LocalArbitratorGaugeRules.Read(selected.Gameplay));
                    await SendNoticeAsync(context, Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode, packet.Sequence,
                        Client110AdvancedDungeonPackets.N2441ArbitratorGauge(gauge), token);
                }
                // 组队模式下 LocalPartyDungeonHost 接管 C42 退图回城后，成员落地 C35/C36 时若本轮暮色已离开副本且未通关，及时清理活跃态并广播 N2325(state=4)
                if (packet.Opcode is 35 or 36)
                {
                    var townRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    if (townRun is null or { Phase: LocalDungeonPhase.Idle })
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        var semiState = semiScope.State;
                        byte[]? retreatNotice = null;
                        lock (semiState.SyncRoot)
                        {
                            if (semiState.Active == ActiveKind.NoblesseSemi && semiState.NoblesseSemiEnteredDungeon && semiState.NoblesseSemiState == 2)
                            {
                                semiState.Active = ActiveKind.None;
                                semiState.NoblesseSemiState = SemiRaidEndState;
                                semiState.NoblesseSemiEnteredDungeon = false;
                                retreatNotice = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                            }
                        }
                        if (retreatNotice is not null)
                        {
                            await BroadcastNoticesAsync(semiScope, context, packet.Sequence,
                                [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, retreatNotice)], token);
                        }
                    }
                }

                await SyncUnknownForestTownStateAsync(context, packet, charId, runtime, now, token);
                await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingMeisterRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingNoblesseSemiRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingSimpleAdvancedRewardsAsync(context, packet.Sequence, state, runtime, token);
                return result;
            }

            // 2. 机械七战神 1/2 阶段清房与代号：盖波加 F1~F3 电梯计分 / F4 通关结算
            if (packet.Opcode is 39 or 45 or 46 or 117)
            {
                var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
                // 机械七战神 1 阶段 (400001561)：DNF.exe 0x15e5955 实证，击败 Boss 通关瞬间必须广播 N2181(phase=0, state=3)，
                // 触发客户端关闭战车 UI(0xb2)、销毁载具并拉起过场动画窗 0x642，播完或 ESC 跳过后发 C1645(1) 安全回城切二阶段。
                if (afterRun is { DungeonCleared: true, Definition.Id: MeisterPhase1DungeonId })
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    byte[]? phase1ClearNotice = null;
                    lock (meisterState.SyncRoot)
                    {
                        if (meisterState.Active == ActiveKind.Meister
                            && meisterState.MeisterPhase == 0
                            && (meisterState.MeisterState != 3 || !meisterState.MeisterPhase1Completed))
                        {
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterState = 3;
                            phase1ClearNotice = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        }
                    }
                    if (phase1ClearNotice is not null)
                    {
                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, phase1ClearNotice)], token);
                    }
                }
                if (afterRun?.Definition?.Id == MeisterPhase2DungeonId)
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    var notices = new List<(ushort Opcode, byte[] Body)>(2);
                    bool roomCleared = afterRun.Room is { } clearedRoom && IsRoomCleared(afterRun, clearedRoom);

                    if (roomCleared || afterRun.DungeonCleared)
                    {
                        bool isBossOrNamedRoom = false;
                        var matchedBossIndices = new List<int>(4);
                        if (roomCleared && afterRun.Room is { } room)
                        {
                            isBossOrNamedRoom = afterRun.Definition is { } def
                                && room.X == def.BossX && room.Y == def.BossY;
                            for (int i = 0; i < room.Monsters.Length; i++)
                            {
                                var monster = room.Monsters[i];
                                if (monster.Type == 3)
                                    isBossOrNamedRoom = true;
                                int bossIdx = Array.IndexOf(MeisterBossMonsterCodes, monster.Code);
                                if (bossIdx >= 0)
                                {
                                    isBossOrNamedRoom = true;
                                    if (!matchedBossIndices.Contains(bossIdx))
                                        matchedBossIndices.Add(bossIdx);
                                }
                            }
                        }

                        lock (meisterState.SyncRoot)
                        {
                            bool partProgressChanged = false;
                            for (int i = 0; i < matchedBossIndices.Count; i++)
                            {
                                int idx = matchedBossIndices[i];
                                // DNF.exe 0x15e3508..0x15e364c 实证：N2181 partProgress[0..3] 必须写入击破领主的真实怪物 ID
                                // （407003280/3556/2200/3879），才能同时触发 4 个脚本全局变量 *_Kill 与 N2248 > 0 计数联动！
                                if (meisterState.MeisterPartProgress[idx] != MeisterBossMonsterCodes[idx])
                                {
                                    meisterState.MeisterPartProgress[idx] = MeisterBossMonsterCodes[idx];
                                    partProgressChanged = true;
                                }
                            }

                            bool gridsChanged = false;
                            if (roomCleared && afterRun.Room is { } r)
                            {
                                var coord = new Client110GridCoord(r.X, r.Y);
                                if (!meisterState.MeisterClearedGrids.Contains(coord))
                                {
                                    if (meisterState.MeisterClearedGrids.Count < 16)
                                    {
                                        meisterState.MeisterClearedGrids.Add(coord);
                                        if (isBossOrNamedRoom)
                                            meisterState.MeisterBossGrids.Add(coord);
                                        gridsChanged = true;
                                    }
                                    else if (isBossOrNamedRoom)
                                    {
                                        int replaceIdx = -1;
                                        for (int i = 0; i < meisterState.MeisterClearedGrids.Count; i++)
                                        {
                                            if (!meisterState.MeisterBossGrids.Contains(meisterState.MeisterClearedGrids[i]))
                                            {
                                                replaceIdx = i;
                                                break;
                                            }
                                        }
                                        if (replaceIdx >= 0)
                                        {
                                            meisterState.MeisterClearedGrids.RemoveAt(replaceIdx);
                                            meisterState.MeisterClearedGrids.Add(coord);
                                            meisterState.MeisterBossGrids.Add(coord);
                                            gridsChanged = true;
                                        }
                                    }
                                }
                                else if (isBossOrNamedRoom)
                                {
                                    meisterState.MeisterBossGrids.Add(coord);
                                }
                            }

                            if (gridsChanged)
                            {
                                notices.Add((Client110AdvancedDungeonPackets.MeisterClearedGridsNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2244MeisterClearedGrids(meisterState.MeisterClearedGrids.ToArray())));
                            }

                            if (afterRun.DungeonCleared)
                            {
                                bool becameClearedEnd = meisterState.MeisterState != SemiRaidEndState
                                    || meisterState.Active == ActiveKind.Meister
                                    || partProgressChanged;
                                meisterState.MeisterPhase = 1;
                                meisterState.MeisterState = SemiRaidEndState;
                                meisterState.Active = ActiveKind.None;
                                meisterState.ResetMeisterVoteLocked();
                                if (becameClearedEnd)
                                {
                                    notices.Add((Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                                        BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: 1, subStateOverride: SemiRaidClearSubState)));
                                }
                            }
                            else if (partProgressChanged)
                            {
                                notices.Add((Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                                    BuildMeisterInfo(meisterState, null, now)));
                            }
                        }

                        if (notices.Count > 0)
                            await BroadcastNoticesAsync(meisterScope, context, packet.Sequence, notices, token);
                    }

                    // A failed progress notification can leave the clear committed before rewards run.
                    // Replay must reach the existing reward guard instead of requiring a new clear edge.
                    if (afterRun is { DungeonCleared: true })
                        await CommitMeisterClearRewardsAsync(meisterScope, context, packet.Sequence, runtime, now, token);
                }

                // 毁坏的寂静城 / 白云溪谷 / 索利达里斯 图内推进、通关瞬间推 state=3 及原子直发专属通关奖励
                if (afterRun?.Definition?.Id is DcodDungeonId or WhiteCloudValleyDungeonId or SolidarisDungeonId)
                {
                    var simpleScope = runtime.ResolveMeisterScope(context, charId);
                    await HandleSimpleSemiRaidInDungeonProgressAsync(afterRun, simpleScope, context, packet.Sequence, runtime, now, token);
                }

                // 未知之森 (100003392 / 100003393) 通关瞬间广播 N2419 + N2418(state=3) 并原子直发奖励礼盒
                if (afterRun is { DungeonCleared: true, Definition.Id: var clearedUfId }
                    && clearedUfId is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                {
                    var ufScope = runtime.ResolveMeisterScope(context, charId);
                    await TryCommitUnknownForestClearAsync(ufScope, context, packet.Sequence, clearedUfId, runtime, now, token);
                }

                // 贵族机要：暮色 (100003315) 图内实时推进 4 领主 / 边路网格进度、记录博尔特自毁补偿，并在通关瞬间幂等入队全队 PVF 奖励 + 广播 N2325(state=3)
                if (afterRun?.Definition is { Id: NoblesseSemiDungeonId } semiDef)
                {
                    var semiScope = runtime.ResolveMeisterScope(context, charId);
                    var semiState = semiScope.State;
                    byte[]? liveNotice = null;
                    bool shouldEnqueueClearRewards = false;

                    lock (semiState.SyncRoot)
                    {
                        semiState.NoblesseSemiEnteredDungeon = true;
                        semiState.NoblesseSemiDifficulty = Math.Clamp((int)semiDef.Difficulty, 0, 2);
                        if (semiState.Active != ActiveKind.NoblesseSemi && !afterRun.DungeonCleared)
                        {
                            semiState.Active = ActiveKind.NoblesseSemi;
                            semiState.NoblesseSemiState = 2;
                            if (semiState.NoblesseSemiStartedAtUnix == 0)
                                semiState.NoblesseSemiStartedAtUnix = now;
                        }

                        // 记录博尔特MX-3 (100008790) 本局是否发生脚本自毁（C39 owner=0xFFFF），通关时自动补偿一次博尔特 105 史诗 Roll
                        if (packet.Opcode == 39 && afterRun.Room is { MapId: 100008790u }
                            && packet.Body.Length >= 8
                            && BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(6, 2)) == ushort.MaxValue)
                        {
                            semiState.NoblesseSemiVoltScriptedKill = true;
                        }

                        bool gridChanged = false;
                        for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                        {
                            var node = semiState.NoblesseSemiNodes[i];
                            if (node.Cleared != 0)
                                continue;
                            bool roomNowCleared = afterRun.ClearedRooms.Contains((node.X, node.Y))
                                || (afterRun.Room is { } curRoom && curRoom.X == node.X && curRoom.Y == node.Y && IsRoomCleared(afterRun, curRoom));
                            if (roomNowCleared)
                            {
                                semiState.NoblesseSemiNodes[i] = node with { Cleared = 1 };
                                gridChanged = true;
                            }
                        }

                        if (afterRun.DungeonCleared)
                        {
                            bool becameCleared = semiState.NoblesseSemiState != SemiRaidEndState || !semiState.NoblesseSemiRewardGranted;
                            for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                            {
                                if (semiState.NoblesseSemiNodes[i].X == 5 && semiState.NoblesseSemiNodes[i].Y == 1)
                                    semiState.NoblesseSemiNodes[i] = semiState.NoblesseSemiNodes[i] with { Cleared = 1 };
                            }
                            semiState.NoblesseSemiState = SemiRaidEndState;
                            semiState.Active = ActiveKind.None;
                            if (becameCleared)
                            {
                                liveNotice = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidClearSubState);
                                shouldEnqueueClearRewards = !semiState.NoblesseSemiRewardGranted;
                            }
                        }
                        else if (gridChanged)
                        {
                            liveNotice = BuildNoblesseSemiInfo(semiState, stateOverride: 2, now);
                        }
                    }

                    if (shouldEnqueueClearRewards)
                        await CommitNoblesseSemiClearRewardsAsync(semiScope, context, packet.Sequence, runtime, now, token);

                    if (liveNotice is not null)
                    {
                        await BroadcastNoticesAsync(semiScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, liveNotice)], token);
                    }
                }

                // 代号：盖波加 F1~F3 电梯间通关时幂等结算本层积分、置 isStageCleared=1 并刷新 N2361 计分板
                if (afterRun is { DungeonCleared: true, Definition.Id: var clearedGbId }
                    && clearedGbId is 100003322u or 100003323u or 100003324u)
                {
                    int stageIdx = Array.IndexOf(GaeBolgStageDungeonIds, clearedGbId);
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool scoreBroadcastNeeded = false;
                    lock (gbState.SyncRoot)
                    {
                        bool awarded = AwardGaeBolgStageScoreLocked(gbState, stageIdx);
                        if (awarded || !gbState.GaeBolgStageCleared)
                        {
                            gbState.GaeBolgStageCleared = true;
                            scoreBroadcastNeeded = true;
                        }
                    }
                    if (scoreBroadcastNeeded)
                        await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                }

                // 代号：盖波加 F4 3/4 阶段 (100003325 Maze 1 map100008824)：
                // 击杀赫兹 (109015883) 后立即向全队广播 N2361[+0x35]=1 (isClearedHerz)，
                // 客户端 0xa96031 -> 0xa84440 置位 c:is_cleared_herz=1 并切换 Boss 血条至 109015728..109015731，
                // 驱动 phase_die_02/action/loop.act 在 15s 窗口内唤出 3Phase 盖波加本体 (109015730)。
                if (afterRun is { DungeonCleared: false, Definition: { Id: var gbF4Id, MazeIndex: 1 } gbF4Def }
                    && gbF4Id == GaeBolgStageDungeonIds[3]
                    && IsGaeBolgHerzDead(afterRun, gbF4Def))
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool herzBroadcastNeeded = false;
                    lock (gbState.SyncRoot)
                    {
                        if (!gbState.GaeBolgHerzCleared)
                        {
                            gbState.GaeBolgHerzCleared = true;
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = 3;
                            gbState.GaeBolgState = 2;
                            gbState.GaeBolgSubState = 0;
                            herzBroadcastNeeded = true;
                        }
                    }
                    if (herzBroadcastNeeded)
                        await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                }

                // 代号：盖波加 F4 (100003325) 通关时（支持 C39/C117/C46 任意入口幂等防重）广播 N2362 + N2361(state=3, subState=1) 并入队全员奖励
                if (afterRun is { DungeonCleared: true } && afterRun.Definition?.Id == GaeBolgStageDungeonIds[3])
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    await TryCommitGaeBolgF4ClearAsync(gbScope, context, packet.Sequence, runtime, now, token);
                }
                return result;
            }

            // 3. C42/C72 副本退图：仅当副本已真正退出（放过 ChoicePreview 预览包）时推进多阶段状态机或结束本轮半团本
            if (packet.Opcode is 42 or 72 && beforeDungeonId != 0)
            {
                var afterExitRun = context.Session.Snapshot.Get<LocalDungeonState>();
                if (HasDungeonTrulyExited(afterExitRun, result))
                {
                    if (beforeDungeonId is MeisterPhase1DungeonId or MeisterPhase2DungeonId)
                    {
                        var meisterScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleMeisterExitAsync(meisterScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId is 100003322u or 100003323u or 100003324u or 100003325u)
                    {
                        var gbScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleGaeBolgExitAsync(gbScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId == NoblesseSemiDungeonId)
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleNoblesseSemiExitAsync(semiScope, context, packet.Sequence, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId is DcodDungeonId or WhiteCloudValleyDungeonId or SolidarisDungeonId)
                    {
                        var simpleScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleSimpleSemiRaidExitAsync(simpleScope, context, packet.Sequence, beforeDungeonId, wasCleared, now, token);
                    }
                    else if (beforeDungeonId is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                    {
                        var ufScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleUnknownForestExitAsync(ufScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingMeisterRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingNoblesseSemiRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingSimpleAdvancedRewardsAsync(context, packet.Sequence, state, runtime, token);
                }
            }

            return result;
        }
    }

    private static WirePacket TryRewriteGaeBolgEntryPacket(
        WirePacket packet,
        CharacterState gbState,
        uint now,
        uint charId)
    {
        if (packet.Opcode == 15 && packet.Body.Length is 4 or 6)
        {
            uint reqTarget = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            uint targetDungeon = reqTarget;
            lock (gbState.SyncRoot)
            {
                if (gbState.Active == ActiveKind.GaeBolg
                    && gbState.GaeBolgStage is >= 1 and <= 3
                    && reqTarget == GaeBolgStageDungeonIds[0])
                {
                    targetDungeon = GaeBolgStageDungeonIds[gbState.GaeBolgStage];
                }
            }
            if (targetDungeon != reqTarget)
            {
                byte[] rewritten = (byte[])packet.Body.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(rewritten, targetDungeon);
                return packet with { Body = rewritten };
            }
            return packet;
        }

        if (packet.Opcode == 16 && packet.Body.Length is 21 or 25)
        {
            uint reqDungeon = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            if (Array.IndexOf(GaeBolgStageDungeonIds, reqDungeon) < 0)
                return packet;

            byte reqDiff = packet.Body[4];
            uint targetDungeon = reqDungeon;
            byte targetDiff = reqDiff;
            lock (gbState.SyncRoot)
            {
                if (gbState.Active == ActiveKind.GaeBolg
                    && gbState.GaeBolgStage is >= 1 and <= 3
                    && reqDungeon == GaeBolgStageDungeonIds[0])
                {
                    targetDungeon = GaeBolgStageDungeonIds[gbState.GaeBolgStage];
                }

                if (gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty)
                {
                    targetDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeon, gbState.GaeBolgDifficulty);
                }
                else if (gbState.Active == ActiveKind.GaeBolg)
                {
                    // 仅计算目标难度与有效迷宫，切勿在 C16 真正入图前提前把 GaeBolgStage/GaeBolgState 改为 2，
                    // 避免入图失败污染状态机或导致入图后第 1622 行跳过 N2361 全队 HUD 广播。
                    uint fallbackDiff = Math.Min((uint)reqDiff, 3u);
                    targetDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeon, fallbackDiff);
                }
            }

            if (targetDungeon != reqDungeon || targetDiff != reqDiff)
            {
                byte[] rewritten = (byte[])packet.Body.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(rewritten, targetDungeon);
                rewritten[4] = targetDiff;
                return packet with { Body = rewritten };
            }
        }

        return packet;
    }

    private static async ValueTask<RouteResult> HandleGaeBolgDirectMoveAsync(
        WirePacket packet,
        Client110DungeonDirectMoveRequest req,
        RouteContext context,
        uint charId,
        RuntimeState runtime,
        CancellationToken token)
    {
        async ValueTask<RouteResult> RejectAsync(string reason)
        {
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110BakalRaidPackets.Ack2061DirectMoveRejected(4), token);
            return new("Client110GaeBolgDirectMoveRejected", reason);
        }

        var scope = runtime.ResolveMeisterScope(context, charId);
        var gbState = scope.State;
        if (Interlocked.CompareExchange(ref gbState.GaeBolgDirectMoveInProgress, 1, 0) != 0)
            return await RejectAsync("Another elevator admission is in progress");

        try
        {
            var senderSnapshot = context.Session.Snapshot;
            var senderRun = senderSnapshot.Get<LocalDungeonState>();
            uint targetDungeonId = LocalGaeBolgFloorTransition.NextDungeon(senderRun);
            if (senderRun is null || targetDungeonId == 0 || req.DungeonId != targetDungeonId)
                return await RejectAsync("The cleared elevator does not lead to the requested floor");

            int targetStageIdx = Array.IndexOf(GaeBolgStageDungeonIds, targetDungeonId);
            int prevStageIdx = targetStageIdx - 1;
            uint now = runtime.NowUnix();

            var members = scope.OnlineMembers.Select(member => (Member: member, Snapshot: member.Peer.Session.Snapshot)).ToArray();
            int currentStage;
            uint chosenDiff;
            lock (gbState.SyncRoot)
            {
                currentStage = gbState.GaeBolgStage;
                chosenDiff = currentStage == targetStageIdx
                    ? gbState.GaeBolgStageDiffs[targetStageIdx]
                    : gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty
                        ? gbState.GaeBolgDifficulty
                        : Math.Min(req.Difficulty, 3u);
            }
            if (currentStage > targetStageIdx || chosenDiff >= GaeBolgUnselectedDifficulty)
                return await RejectAsync("The party no longer has this elevator destination");

            byte effectiveDiff = ResolveGaeBolgEffectiveDungeonDifficulty(targetDungeonId, chosenDiff);
            var destinationMembers = members
                .Where(row => row.Snapshot.Active && row.Snapshot.Get<LocalDungeonState>() is
                    { RunId: var runId, Definition: { Id: var id, Difficulty: var difficulty }, Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                    && runId != Guid.Empty && id == targetDungeonId && difficulty == effectiveDiff)
                .Select(row => (Member: row.Member, Run: row.Snapshot.Get<LocalDungeonState>()!))
                .ToArray();

            LocalDungeonPlanningIdentity identity;
            bool retry = currentStage == targetStageIdx;
            if (retry)
            {
                if (destinationMembers.FirstOrDefault().Run is not { } existing
                    || destinationMembers.Any(row => row.Run.RunId != existing.RunId
                        || row.Run.Seed != existing.Seed || row.Run.ActorFirst != existing.ActorFirst))
                    return await RejectAsync("No single matching destination run is available to rejoin");

                identity = new(existing.RunId, existing.Seed, existing.ActorFirst, existing.StartedAtTimestamp);
            }
            else
            {
                if (destinationMembers.Length != 0)
                    return await RejectAsync("A different destination run is already active");
                int actorFirst = members.Max(row => row.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor ?? 402);
                identity = new(Guid.NewGuid(), BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)), actorFirst,
                    System.Diagnostics.Stopwatch.GetTimestamp());
            }

            var entered = new List<(MeisterScopeMember Member, LocalDungeonOutcome Outcome)>();
            bool sharedAdmission = senderRun.SharedPartyGeneration != Guid.Empty;
            if (sharedAdmission)
            {
                var player = LocalPartyIdentity.CaptureSelection(context.Session, context.ChannelId);
                var partyDungeons = runtime.PartyDungeons;
                var cohort = player is null ? null : partyDungeons?.For(player);
                if (player is null || partyDungeons is null || cohort is null
                    || cohort.Roster.Members.Any(member => members.All(row => row.Member.Peer.Session != member.Identity.Session)))
                    return await RejectAsync("The shared elevator requires the current online party");

                var result = await partyDungeons.ExecuteAsync(player,
                    new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                    {
                        Difficulty = effectiveDiff,
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = senderRun
                    }, token);
                if (!result.Accepted || result.Status != "EntryStarted")
                    return await RejectAsync(result.Reason ?? $"Shared admission rejected for dungeon={targetDungeonId}");

                foreach (var projection in result.Members)
                {
                    var member = members.Single(row => row.Member.Peer.Session == projection.Identity.Session).Member;
                    entered.Add((member, (LocalDungeonOutcome)projection.Outcome));
                }
                context.ScheduleSharedDungeonLoading?.Invoke(context, entered[0].Outcome.Run.RunId);
            }
            else
            {
                var senderOutcome = await SubmitGaeBolgDirectEnterAsync(context.Session, senderRun, targetDungeonId,
                    effectiveDiff, identity, token);
                if (senderOutcome is null)
                    return await RejectAsync($"Admission rejected for dungeon={targetDungeonId}");
                entered.Add((scope.OnlineMembers.Single(member => member.Peer.Session == context.Session), senderOutcome));
            }

            if (!retry)
            {
                lock (gbState.SyncRoot)
                {
                    AwardGaeBolgStageScoreLocked(gbState, prevStageIdx);
                    gbState.Active = ActiveKind.GaeBolg;
                    gbState.GaeBolgStage = targetStageIdx;
                    gbState.GaeBolgState = 2;
                    gbState.GaeBolgSubState = 0;
                    gbState.GaeBolgStageCleared = false;
                    gbState.GaeBolgDifficulty = chosenDiff;
                    if (targetStageIdx == 3)
                        gbState.GaeBolgHerzCleared = false;
                    if (gbState.GaeBolgStartedAtUnix == 0)
                        gbState.GaeBolgStartedAtUnix = now;
                    bool needAssignDevices = gbState.GaeBolgStageDiffs[targetStageIdx] != chosenDiff
                        || gbState.GaeBolgSecurityDevices12[targetStageIdx * 3] < 0;
                    gbState.GaeBolgStageDiffs[targetStageIdx] = chosenDiff;
                    gbState.ClearGaeBolgAdviceCandidatesLocked();
                    if (needAssignDevices)
                        AssignGaeBolgStageSecurityDevicesLocked(gbState, targetStageIdx, chosenDiff,
                            now ^ charId ^ (uint)(targetStageIdx * 131));
                }
            }

            int pendingPeers = 0;
            foreach (var row in sharedAdmission ? [] : members)
            {
                var peer = row.Member.Peer.Session;
                if (peer == context.Session || destinationMembers.Any(destination => destination.Member.Peer.Session == peer))
                    continue;
                var peerRun = row.Snapshot.Get<LocalDungeonState>();
                if (!row.Snapshot.Active || peerRun is null || LocalGaeBolgFloorTransition.NextDungeon(peerRun) != targetDungeonId)
                {
                    pendingPeers++;
                    continue;
                }
                var peerOutcome = await SubmitGaeBolgDirectEnterAsync(peer, peerRun, targetDungeonId, effectiveDiff, identity, token);
                if (peerOutcome is null)
                    pendingPeers++;
                else
                    entered.Add((row.Member, peerOutcome));
            }

            // Release the native direct-move wait only after the sender's new run has committed.
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110BakalRaidPackets.Ack2061DirectMoveAccepted(), token);
            var enteredMembers = entered.Select(row => row.Member).ToList();
            await BroadcastGaeBolgInfoAsync(scope with { OnlineMembers = enteredMembers }, context, packet.Sequence, gbState, now, token);
            var destinationRoster = enteredMembers.Concat(destinationMembers.Select(row => row.Member)).OrderBy(member => member.PartySlot).ToList();
            foreach (var (member, outcome) in entered)
            {
                var peerContext = Client110DungeonModule.WithBridgeFlag(member.Peer);
                ushort sequence = peerContext.Session == context.Session ? packet.Sequence : (ushort)0;
                // 电梯跨层属于副本内无缝跨图：严禁重发队友 N2 Mode0/PeerMode1（会重建 P2P 通道导致黑屏/闪退），
                // 首房 N29 尾字节固定为 0xFF（null），并在前后补发全员 N3 State，对齐巴卡尔跨图铁律。
                if (peerContext.Session == context.Session)
                {
                    await SendDirectMoveTeammateStatesAsync(peerContext, destinationRoster, sequence, token);
                    await SendNoticeAsync(peerContext, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
                    await Client110DungeonModule.SendEntryCoreAsync(outcome, peerContext, sequence, acknowledgeEntry: false, token,
                        recipientSlot: null);
                    await SendDirectMoveTeammateStatesAsync(peerContext, destinationRoster, sequence, token);
                }
                else
                {
                    var peerFrames = new List<byte[]>();
                    var capture = peerContext with
                    {
                        SendAsync = (frame, _) =>
                        {
                            peerFrames.Add(frame);
                            return ValueTask.CompletedTask;
                        }
                    };
                    await SendDirectMoveTeammateStatesAsync(capture, destinationRoster, 0, token);
                    await SendNoticeAsync(capture, 27, 0, Client110DungeonPackets.EmptyN27(), token);
                    await Client110DungeonModule.SendEntryCoreAsync(outcome, capture, 0, acknowledgeEntry: false, token,
                        recipientSlot: null);
                    await SendDirectMoveTeammateStatesAsync(capture, destinationRoster, 0, token);
                    var targetRunId = outcome.Run.RunId;
                    if (peerContext.TrySendBatch is not null)
                    {
                        peerContext.TrySendBatchChunked(peerFrames, () => peerContext.Session.Snapshot.Active
                            && peerContext.Session.Snapshot.Get<LocalDungeonState>()?.RunId == targetRunId);
                    }
                    else if (peerContext.Session.Snapshot.Active)
                    {
                        try
                        {
                            foreach (var frame in peerFrames)
                                await peerContext.SendAsync(frame, CancellationToken.None);
                        }
                        catch { /* Isolate disconnected teammate socket failure from requester */ }
                    }
                }
            }

            return new(pendingPeers == 0 ? "Client110GaeBolgDirectMoved" : "Client110GaeBolgDirectMovePartial",
                $"stage={targetStageIdx},dungeon={targetDungeonId},diff={chosenDiff},effectiveDiff={effectiveDiff},pendingPeers={pendingPeers}");
        }
        finally
        {
            Volatile.Write(ref gbState.GaeBolgDirectMoveInProgress, 0);
        }
    }
    private static async ValueTask SendDirectMoveTeammateStatesAsync(
        RouteContext recipient,
        List<MeisterScopeMember> onlineMembers,
        ushort sequence,
        CancellationToken token)
    {
        if (onlineMembers.Count <= 1) return;
        for (int i = 0; i < onlineMembers.Count; i++)
        {
            var memberPeer = onlineMembers[i].Peer;
            var memberChar = memberPeer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if (memberChar is not null)
                await SendNoticeAsync(recipient, 3, sequence, LocalDungeonPackets.State(memberChar.Id), token);
        }
    }

    private static async ValueTask<LocalDungeonOutcome?> SubmitGaeBolgDirectEnterAsync(
        GameSession session,
        LocalDungeonState priorRun,
        uint targetDungeonId,
        byte effectiveDifficulty,
        LocalDungeonPlanningIdentity identity,
        CancellationToken token)
    {
        try
        {
            // The active floor retains the selector permissions. Submit only Enter so a rejected
            // destination can never replace the current run with a detached selector.
            var result = await session.SubmitAsync(
                new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                {
                    Difficulty = effectiveDifficulty,
                    DirectMoveReplaceActive = true,
                    ExpectedPriorRun = priorRun,
                    SharedIdentity = identity
                },
                token);
            return result.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted } committed
                ? committed
                : null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidDataException or LocalEntryLeaseException
            || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }
    private static async ValueTask TryCommitGaeBolgF4ClearAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        byte[]? rewardN2362 = null;
        uint clearScore = 0;
        uint clearSeq = 0;
        ImmutableArray<(uint ItemId, uint Count)> rewardItems = default;

        lock (gbState.SyncRoot)
        {
            if (gbState.GaeBolgF4Cleared)
                return;

            gbState.GaeBolgF4Cleared = true;
            gbState.Active = ActiveKind.GaeBolg;
            gbState.GaeBolgStage = 3;
            // DNF.exe 0xa93920 实证：state=3 + subState=1 播放胜利演出并触发客户端自动发送 C1645(1)
            gbState.GaeBolgState = 3;
            gbState.GaeBolgSubState = 1;
            AwardGaeBolgStageScoreLocked(gbState, 3);
            gbState.GaeBolgTotalScore = Math.Max(gbState.GaeBolgTotalScore, 400u);
            clearScore = gbState.GaeBolgTotalScore;
            rewardItems = BuildGaeBolgClearRewards(clearScore);
            gbState.GaeBolgClearCounter++;
            clearSeq = gbState.GaeBolgClearCounter;

            var category0 = rewardItems
                .Select(r => new Client110GaeBolgRewardItem(r.ItemId, r.Count))
                .ToImmutableArray();
            byte specialCardFlag = (byte)(clearScore >= 600u ? 1 : 0);
            var memberRewards = new List<Client110GaeBolgMemberReward>(Math.Max(1, scope.OnlineMembers.Count));
            var seenSlots = new HashSet<byte>();
            for (int i = 0; i < scope.OnlineMembers.Count; i++)
            {
                byte slot = (byte)Math.Clamp(scope.OnlineMembers[i].PartySlot, 0, 3);
                if (!seenSlots.Add(slot))
                    continue;
                memberRewards.Add(new Client110GaeBolgMemberReward(
                    MemberSlotIndex: slot,
                    HasSpecialCardFlag: specialCardFlag,
                    Categories: [category0, [], [], [], [], []]));
            }
            if (memberRewards.Count == 0)
            {
                memberRewards.Add(new Client110GaeBolgMemberReward(
                    MemberSlotIndex: 0,
                    HasSpecialCardFlag: specialCardFlag,
                    Categories: [category0, [], [], [], [], []]));
            }

            rewardN2362 = Client110AdvancedDungeonPackets.N2362GaeBolgClearReward(clearScore, memberRewards);
            gbState.LastGaeBolgRewardNotice = rewardN2362;
            gbState.GaeBolgTownRewardPushedChars.Clear();
        }

        // 全队每名成员在通关瞬间即原子直发入包落库 MySQL（彻底杜绝未回城前重启/掉线丢奖），
        // 若副本内提交因并发暂未成功，再退回 PendingGaeBolgRewards 等候区兜底重试。
        var deliveredChars = new HashSet<uint>();
        var immediateItems = rewardItems.Select(static r => (r.ItemId, r.Count, false)).ToImmutableArray();
        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            uint memberCharId = member.CharId;
            if (memberCharId == 0 || !deliveredChars.Add(memberCharId))
                continue;
            string deliveryKey = $"client110:gaebolg:{memberCharId}:{scope.StateKey}:{clearSeq}:{now}";
            ushort memberSeq = member.Peer.Session.Id == senderContext.Session.Id ? sequence : (ushort)0;
            bool ok = await TryDeliverDirectRewardImmediateAsync(
                member.Peer, memberSeq, deliveryKey,
                sender: "代号：盖波加",
                subject: "代号：盖波加通关奖励",
                body: $"恭喜完成代号：盖波加作战（总评分：{clearScore}），请查收能量核心奖励。",
                optionRuleContent: "gaebolg",
                difficulty: 0,
                items: immediateItems,
                runtime, token);
            if (!ok)
            {
                var ownState = runtime.GetOrCreate(memberCharId);
                lock (ownState.SyncRoot)
                    ownState.PendingGaeBolgRewards.Enqueue(new GaeBolgPendingReward(deliveryKey, clearScore, rewardItems));
            }
        }

        if (rewardN2362 is not null)
        {
            await BroadcastGaeBolgInfoAsync(scope, senderContext, sequence, gbState, now, token,
                rewardNoticeBefore: rewardN2362);
        }
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, GaeBolgStageDungeonIds[3], isRewardClear: true, token);
    }

    private static async ValueTask ReturnPartyToGaeBolgWaitingAreaAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        byte[]? cachedN2362;
        lock (gbState.SyncRoot)
        {
            // DNF.exe 0xa93790 / 0xa94e36 实证：state=5 + subState=1 在等候区保活 0x22e 最终结算奖励窗口，绝不提前发 state=7 秒关弹窗
            gbState.GaeBolgState = 5;
            gbState.GaeBolgSubState = 1;
            cachedN2362 = gbState.LastGaeBolgRewardNotice;
        }

        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            var memberContext = member.Peer;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            bool isSender = memberSession == senderContext.Session;
            byte[] memberInfoN2361;
            lock (gbState.SyncRoot)
                memberInfoN2361 = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(member.PartySlot, 0, 3));

            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            bool inGaeBolgF4 = memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                && dgnId == GaeBolgStageDungeonIds[3];

            LocalCharacter? returnedChar = null;
            if (inGaeBolgF4)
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
                // 严格帧序：先 Area/Town 切回等候区 (170, 2)，再推 N2361(state=5, subState=1) 与 N2362；
                // 后续城镇落地 C35/C120/C143 会再补推一次 N2362，确保重建后的 0x22e 窗口切至 mode=4 翻牌结算页。
                if (returnedChar is not null)
                {
                    var waitingActor = LocalEntryModule.View(returnedChar) with
                    {
                        Town = (byte)CodeNameGaeBolgTownId,
                        Area = 2,
                        X = GaeBolgWaitingAreaX,
                        Y = GaeBolgWaitingAreaY,
                        Direction = 0
                    };
                    await SendNoticeAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(waitingActor), token);
                    await SendNoticeAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(waitingActor), token);
                }
                await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, sequence, memberInfoN2361, token);
                if (cachedN2362 is not null)
                    await SendNoticeAsync(senderContext, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, sequence, cachedN2362, token);
                await Client110DungeonModule.ProjectSpecialRewards110Async(senderContext, sequence, token);
                var ownState = runtime.GetOrCreate(member.CharId);
                await FlushPendingGaeBolgRewardsAsync(senderContext, sequence, ownState, runtime, token);
                continue;
            }

            if (memberContext.TrySendBatch is not null)
            {
                var frames = new List<byte[]>(4);
                if (returnedChar is not null)
                {
                    var waitingActor = LocalEntryModule.View(returnedChar) with
                    {
                        Town = (byte)CodeNameGaeBolgTownId,
                        Area = 2,
                        X = GaeBolgWaitingAreaX,
                        Y = GaeBolgWaitingAreaY,
                        Direction = 0
                    };
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(waitingActor)));
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(waitingActor)));
                }
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, 0, memberInfoN2361));
                if (cachedN2362 is not null)
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, 0, cachedN2362));
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask HandleGaeBolgExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var gbState = scope.State;
        int idx = Array.IndexOf(GaeBolgStageDungeonIds, exitedDungeonId);
        if (idx < 0)
            return;

        if (idx == 3 && wasCleared)
        {
            bool alreadyInWaitingRewardState;
            lock (gbState.SyncRoot)
                alreadyInWaitingRewardState = gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5;

            if (!alreadyInWaitingRewardState)
            {
                // 玩家通关 F4 后未走 C1645 而直接 C42/C72 退图：
                // 绝不可立即发 state=7 秒关 0x22e，必须进入 state=5, subState=1 并保留 N2362 供等候区弹出翻牌面板。
                await TryCommitGaeBolgF4ClearAsync(scope, context, sequence, runtime, now, token);
                byte[]? rewardN2362;
                lock (gbState.SyncRoot)
                {
                    gbState.GaeBolgState = 5;
                    gbState.GaeBolgSubState = 1;
                    gbState.GaeBolgTownRewardPushedChars.Clear();
                    rewardN2362 = gbState.LastGaeBolgRewardNotice;
                }
                await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token,
                    rewardNoticeAfter: rewardN2362);
                await Client110DungeonModule.ProjectSpecialRewards110Async(context, sequence, token);
                return;
            }

            lock (gbState.SyncRoot)
            {
                gbState.ResetGaeBolgLocked();
                gbState.Active = ActiveKind.None;
            }
            await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token);
            await Client110DungeonModule.ProjectSpecialRewards110Async(context, sequence, token);
            return;
        }

        lock (gbState.SyncRoot)
        {
            if (idx < 3 && wasCleared)
            {
                AwardGaeBolgStageScoreLocked(gbState, idx);
                gbState.Active = ActiveKind.GaeBolg;
                gbState.GaeBolgStage = idx + 1;
                gbState.GaeBolgState = 2;
                gbState.GaeBolgSubState = 0;
                gbState.GaeBolgStageCleared = false;
                gbState.ClearGaeBolgAdviceCandidatesLocked();
            }
            else if (gbState.Active == ActiveKind.GaeBolg)
            {
                // 中途撤退/团灭回等候区：保留当前作战阶段供再次进门继续挑战当前区域，不退回第 1 区
                gbState.GaeBolgStage = Math.Max(gbState.GaeBolgStage, idx);
                gbState.GaeBolgState = 2;
                gbState.GaeBolgSubState = 0;
                gbState.GaeBolgStageCleared = false;
            }
        }
        await BroadcastGaeBolgInfoAsync(scope, context, sequence, gbState, now, token);
    }

    private static bool HasDungeonTrulyExited(LocalDungeonState? afterRun, RouteResult innerResult)
    {
        if (innerResult.Outcome is "LocalDungeonSettlementChoicePreview"
            or "LocalDungeonSettlementExitConfirmed"
            or "LocalDungeonSettlementRejected"
            or "LocalPartyDungeonCloseReplay"
            or "LocalRevivalRejected"
            or "LocalRevivalIgnored")
        {
            return false;
        }

        if (afterRun is null or { Phase: LocalDungeonPhase.Idle })
            return true;

        return innerResult.Outcome == "InnerOk";
    }

    private static bool IsRoomCleared(LocalDungeonState run, LocalDungeonRoom room)
    {
        if (run.ClearedRooms.Contains((room.X, room.Y)))
            return true;

        bool hasBlocking = false;
        for (int i = 0; i < room.Monsters.Length; i++)
        {
            if (room.Monsters[i].BlocksRoom)
            {
                hasBlocking = true;
                break;
            }
        }
        if (!hasBlocking)
            return true;

        ushort first;
        try
        {
            first = run.Definition is not null
                ? LocalDungeonNavigation.ActorBase(run)
                : run.ActorFirst;
        }
        catch (InvalidDataException)
        {
            first = run.ActorFirst;
        }

        for (int i = 0; i < room.Monsters.Length; i++)
        {
            if (!room.Monsters[i].BlocksRoom)
                continue;
            ushort actor = checked((ushort)(first + i));
            if (!run.DeadActors.Contains(actor))
                return false;
        }
        return true;
    }

    private static async ValueTask CommitMeisterClearRewardsAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var meisterState = scope.State;
        lock (meisterState.SyncRoot)
        {
            if (meisterState.MeisterPhase2RewardGranted)
                return;
            meisterState.MeisterPhase2RewardGranted = true;
            meisterState.MeisterClearCounter++;
        }
        // 机械七战神 2 阶段 (400001392) 通关奖励已统一并入官方 4 选 1 真实翻牌 (Client110AdvancedClearCardPlanner / N35 + C71)，
        // 此处仅推进幂等标记并刷新周次统计，杜绝与翻牌重复双发。
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, MeisterPhase1DungeonId, isRewardClear: true, token);
    }

    private static async ValueTask ReturnMeisterPhase1MembersToTownAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        CancellationToken token)
    {
        for (int i = 0; i < scope.OnlineMembers.Count; i++)
        {
            var member = scope.OnlineMembers[i];
            var memberContext = member.Peer;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: MeisterPhase1DungeonId })
                continue;

            LocalCharacter? returnedChar = null;
            try
            {
                if (memberRun.Phase == LocalDungeonPhase.Loading)
                    await memberSession.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                var returnEffect = await memberSession.SubmitAsync(new LocalDungeonReturnCommand(), token);
                if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } ch })
                    returnedChar = ch;
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }

            if (returnedChar is null)
                continue;

            var townActor = LocalEntryModule.View(returnedChar);
            byte[] areaBody = Client110EntryPackets.Area(townActor);
            byte[] townBody = Client110EntryPackets.Town(townActor);
            if (memberSession == senderContext.Session)
            {
                await SendNoticeAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, areaBody, token);
                await SendNoticeAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, townBody, token);
            }
            else if (memberContext.TrySendBatch is not null)
            {
                byte[][] frames =
                [
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.AreaOpcode, 0, areaBody),
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.TownOpcode, 0, townBody)
                ];
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask HandleMeisterExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var meisterState = scope.State;
        switch (exitedDungeonId)
        {
            case MeisterPhase1DungeonId:
            {
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    if (wasCleared)
                    {
                        if (!(meisterState.Active == ActiveKind.Meister && meisterState.MeisterPhase == 1 && meisterState.MeisterState == 2))
                        {
                            meisterState.Active = ActiveKind.Meister;
                            meisterState.MeisterPhase = 1;
                            meisterState.MeisterState = 2;
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterPhase2RewardGranted = false;
                            if (meisterState.MeisterStartedAtUnix == 0)
                                meisterState.MeisterStartedAtUnix = now;
                            info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                        }
                    }
                    else if (meisterState.Active == ActiveKind.Meister && meisterState.MeisterPhase == 0)
                    {
                        // 1 阶段未击杀退图（非 C1735 主动放弃）：平稳推进至 2 阶段
                        meisterState.MeisterPhase = 1;
                        meisterState.MeisterState = 2;
                        meisterState.MeisterPhase1Completed = true;
                        meisterState.MeisterPhase2RewardGranted = false;
                        if (meisterState.MeisterStartedAtUnix == 0)
                            meisterState.MeisterStartedAtUnix = now;
                        info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }

            case MeisterPhase2DungeonId when wasCleared:
            {
                bool alreadyEnded;
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    alreadyEnded = meisterState.Active == ActiveKind.None
                        && meisterState.MeisterPhase == 1
                        && meisterState.MeisterState == SemiRaidEndState;
                }
                if (!alreadyEnded)
                    await CommitMeisterClearRewardsAsync(scope, context, sequence, runtime, now, token);

                lock (meisterState.SyncRoot)
                {
                    alreadyEnded = meisterState.Active == ActiveKind.None
                        && meisterState.MeisterPhase == 1
                        && meisterState.MeisterState == SemiRaidEndState;
                    meisterState.MeisterPhase = 1;
                    meisterState.MeisterState = SemiRaidEndState;
                    meisterState.Active = ActiveKind.None;
                    // 注意：不可在此处重置 MeisterPhase2RewardGranted（由下次 C1986 / C2062 / 1->2 阶段切换负责复位），
                    // 避免多人依次发 C42/C72 退图时重复入队发放第二份通关奖励。
                    meisterState.ResetMeisterVoteLocked();
                    if (!alreadyEnded)
                        info = BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: 1, subStateOverride: SemiRaidClearSubState);
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }

            case MeisterPhase2DungeonId when !wasCleared:
            {
                byte[]? info = null;
                lock (meisterState.SyncRoot)
                {
                    if (meisterState.Active == ActiveKind.Meister)
                    {
                        meisterState.Active = ActiveKind.None;
                        meisterState.MeisterPhase = -1;
                        meisterState.MeisterState = SemiRaidEndState;
                        meisterState.ResetMeisterVoteLocked();
                        info = BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState);
                    }
                }
                if (info is not null)
                {
                    await BroadcastNoticesAsync(scope, context, sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                }
                break;
            }
        }
    }

    private static async ValueTask HandleSimpleSemiRaidExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        uint now,
        CancellationToken token)
    {
        var state = scope.State;
        uint endSubState = wasCleared ? SemiRaidClearSubState : SemiRaidAbortSubState;
        switch (exitedDungeonId)
        {
            case DcodDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.DcodState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.Dcod || state.DcodState == 2)
                    {
                        state.DcodState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, endSubState, 0, 0, 0, 0, state.DcodAttributes);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                break;
            }

            case WhiteCloudValleyDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.WcvState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.WhiteCloudValley || state.WcvState == 2)
                    {
                        state.WcvState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, endSubState, 0, 0, state.WcvProgressScore, 0, 0,
                            progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info)], token);
                break;
            }

            case SolidarisDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.SolidarisState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.Solidaris || state.SolidarisState == 2)
                    {
                        state.SolidarisState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: endSubState);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info)], token);
                break;
            }
        }
    }

    private static async ValueTask ResetActiveSemiRaidAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        CharacterState state,
        uint now,
        CancellationToken token)
    {
        ActiveKind prior;
        byte[]? resetNotice = null;
        ushort noticeOpcode = 0;

        lock (state.SyncRoot)
        {
            state.CancelStartCountdownLocked();
            prior = state.Active;
            state.Active = ActiveKind.None;
            state.ResetMeisterVoteLocked();
            switch (prior)
            {
                case ActiveKind.Meister:
                    state.MeisterPhase = -1;
                    state.MeisterState = SemiRaidEndState;
                    state.MeisterPhase1Completed = false;
                    state.MeisterPhase1Exited = false;
                    state.MeisterPhase2RewardGranted = false;
                    state.MeisterStartedAtUnix = 0;
                    Array.Clear(state.MeisterPartProgress);
                    state.MeisterClearedGrids.Clear();
                    state.MeisterBossGrids.Clear();
                    noticeOpcode = Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode;
                    resetNotice = BuildMeisterInfo(state, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.Dcod:
                    state.DcodState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, 0, 0, state.DcodAttributes);
                    break;
                case ActiveKind.NoblesseSemi:
                    state.NoblesseSemiState = SemiRaidEndState;
                    state.NoblesseSemiEnteredDungeon = false;
                    noticeOpcode = Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode;
                    resetNotice = BuildNoblesseSemiInfo(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.WhiteCloudValley:
                    state.WcvState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, state.WcvProgressScore, 0, 0,
                        progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty);
                    break;
                case ActiveKind.Solidaris:
                    state.SolidarisState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode;
                    resetNotice = BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.GaeBolg:
                    state.ResetGaeBolgLocked();
                    break;
                case ActiveKind.UnknownForest:
                    state.UnknownForestState = 5;
                    state.UnknownForestSubState = 2;
                    state.UnknownForestCleared = false;
                    state.LastUnknownForestRewardNotice = null;
                    noticeOpcode = Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 2, 0);
                    break;
            }
        }

        if (prior == ActiveKind.GaeBolg)
        {
            await BroadcastGaeBolgInfoAsync(scope, context, sequence, state, now, token);
            return;
        }

        if (resetNotice is not null)
        {
            await BroadcastNoticesAsync(scope, context, sequence, [(noticeOpcode, resetNotice)], token);
        }
    }

    private static volatile RuntimeState? _activeRuntime;

    internal static async ValueTask NotifyPartyRosterChangedAsync(
        LocalPartyRoster? beforeRoster,
        RouteContext anchorContext,
        CancellationToken token = default)
    {
        if (beforeRoster is null || _activeRuntime is not { } runtime)
            return;
        await ReconcilePartyDepartureCoreAsync(runtime, beforeRoster, anchorContext, 0, runtime.NowUnix(), token);
    }

    private static (ushort Opcode, byte[] Body)? BuildSemiRaidAbortNoticeSnapshotLocked(CharacterState state, uint now, uint senderSlot = 0)
        => state.Active switch
        {
            ActiveKind.Meister => (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                BuildMeisterInfo(state, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.Dcod => (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, 0, 0, state.DcodAttributes)),
            ActiveKind.NoblesseSemi => (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode,
                BuildNoblesseSemiInfo(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.WhiteCloudValley => (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, state.WcvProgressScore, 0, 0,
                    progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty)),
            ActiveKind.Solidaris => (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode,
                BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.UnknownForest => (Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 2, 0)),
            ActiveKind.GaeBolg => (Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode,
                BuildGaeBolgInfo(new CharacterState(), now, Math.Min(senderSlot, 3u))),
            _ => null
        };

    private static async ValueTask ReconcilePartyDepartureCoreAsync(
        RuntimeState runtime,
        LocalPartyRoster beforeRoster,
        RouteContext anchorContext,
        ushort sequence,
        uint now,
        CancellationToken token)
    {
        if (!runtime.PartyStates.TryGetValue(beforeRoster.Generation, out var partyState))
            return;

        LocalPartyRoster? currentRoster = null;
        if (runtime.Parties is { } parties && parties.ContainsGeneration(beforeRoster.Generation))
        {
            foreach (var m in beforeRoster.Members)
            {
                if (parties.For(m.Identity) is { } r && r.Generation == beforeRoster.Generation)
                {
                    currentRoster = r;
                    break;
                }
            }
        }

        var remainingSessions = currentRoster?.Members.Select(m => m.Identity.Session.Id).ToHashSet() ?? [];

        // 1) 对离开该队伍且仍在线的玩家，若原队伍有活跃半团本，补发终止包解锁其客户端半团本 UI
        foreach (var member in beforeRoster.Members)
        {
            if (remainingSessions.Contains(member.Identity.Session.Id))
                continue;
            var departedCtx = member.Identity.Session == anchorContext.Session
                ? anchorContext
                : anchorContext.OnlinePeer(member.Identity.Session.Id);
            if (departedCtx is null || !departedCtx.Session.Snapshot.Active || !departedCtx.Client110Bridge)
                continue;

            (ushort Opcode, byte[] Body)? abortNotice;
            lock (partyState.SyncRoot)
                abortNotice = BuildSemiRaidAbortNoticeSnapshotLocked(partyState, now, member.Slot);
            if (abortNotice is { } notice)
                await SendNoticeAsync(departedCtx, notice.Opcode, sequence, notice.Body, token);
        }

        // 2) 若整支队伍已彻底解散（最后 1 人也退队），重置并回收 PartyStates 条目
        if (currentRoster is null || currentRoster.Members.Length == 0)
        {
            lock (partyState.SyncRoot)
            {
                partyState.CancelStartCountdownLocked();
                partyState.ResetMeisterVoteLocked();
                partyState.Active = ActiveKind.None;
            }
            runtime.PartyStates.TryRemove(beforeRoster.Generation, out _);
            return;
        }

        // 3) 若队伍仍有幸存者且存在进行中的 C1991 投票，自动剔除离队者槽位并重算是否全员已同意
        RouteContext? survivorAnchor = null;
        uint survivorCharId = 0;
        foreach (var member in currentRoster.Members)
        {
            var candidate = member.Identity.Session == anchorContext.Session
                ? anchorContext
                : anchorContext.OnlinePeer(member.Identity.Session.Id);
            if (candidate is not null && candidate.Session.Snapshot.Active)
            {
                survivorAnchor = candidate;
                survivorCharId = member.Identity.Character;
                break;
            }
        }
        if (survivorAnchor is null || survivorCharId == 0)
            return;

        var survivorScope = runtime.ResolveMeisterScope(survivorAnchor, survivorCharId);
        byte[]? passedVoteBody = null;
        bool shouldResetSemiRaid = false;
        lock (partyState.SyncRoot)
        {
            if (partyState.MeisterVoteActive && survivorScope.OnlineMembers.Count > 0)
            {
                bool allAgreed = true;
                for (int i = 0; i < survivorScope.OnlineMembers.Count; i++)
                {
                    int slot = Math.Clamp(survivorScope.OnlineMembers[i].PartySlot, 0, 7);
                    if (partyState.MeisterVoteVotes[slot] != 1u)
                    {
                        allAgreed = false;
                        break;
                    }
                }
                if (allAgreed)
                {
                    uint voteType = partyState.MeisterVoteType;
                    uint[] snapshotVotes = (uint[])partyState.MeisterVoteVotes.Clone();
                    partyState.ResetMeisterVoteLocked();
                    passedVoteBody = Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(1u, snapshotVotes);
                    shouldResetSemiRaid = voteType == 1;
                }
            }
        }

        if (passedVoteBody is not null)
        {
            await BroadcastNoticesAsync(survivorScope, survivorAnchor, sequence,
                [(Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode, passedVoteBody)], token);
            if (shouldResetSemiRaid)
                await ResetActiveSemiRaidAsync(survivorScope, survivorAnchor, sequence, partyState, now, token);
        }
    }

    private static byte[] BuildMeisterInfo(CharacterState state, int? stateOverride, uint now, int? phaseOverride = null, uint? remainTimeOverride = null, uint subStateOverride = 0u)
    {
        int effectiveState = stateOverride ?? state.MeisterState;
        int effectivePhase = phaseOverride ?? state.MeisterPhase;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        // DNF.exe 0x1415e0698 / 0x1415e288f / 0x1415e4607 实证：
        // N2181[+0x14] ([mgr+0x24]) 是「退图恢复惩罚截止 Unix 时间戳」，若 > GetServerUnixTime() 会立即触发黑白灰屏、
        // NPC 头顶「恢复时间 29:xx」且拦截进图弹窗「恢复期间，无法再次进入地下城」；正常作战必须始终为 0！
        if (remainTimeOverride is { } overrideRemain)
        {
            remain = overrideRemain;
            elapsed = 0u;
        }
        else if (effectiveState is not (4 or SemiRaidEndState or 6))
        {
            if (state.MeisterStartedAtUnix > 0 && effectiveState is 2 or 3)
            {
                elapsed = now >= state.MeisterStartedAtUnix ? now - state.MeisterStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
            }
            else
            {
                remain = 1800u;
                elapsed = 0u;
            }
        }

        return Client110AdvancedDungeonPackets.N2181MeisterInfo(
            phase: effectivePhase,
            state: effectiveState,
            subState: subStateOverride,
            remainTimeSec: remain,
            elapsedTimeSec: elapsed,
            enterDeadlineTs: deadline,
            flagA: (byte)(effectivePhase >= 1 ? 2 : 1),
            driverRole: 4,
            flagB: 0,
            memberRoles: state.MeisterMemberRoles,
            partProgress: state.MeisterPartProgress,
            clearedGrids: state.MeisterClearedGrids.ToArray(),
            securityLevel: state.MeisterSecurityLevel);
    }

    internal static ImmutableArray<(uint ItemId, uint Count)> BuildMeisterClearRewards(uint clearedBossCount)
        =>
        [
            (MeisterGoldenBerylItemId, 120u + clearedBossCount * 20u),
            (MeisterHarmoniousCrystalItemId, 80u + clearedBossCount * 15u),
            (MeisterMistCoreItemId, 100u)
        ];

    /// <summary>
    /// 映射盖波加阶段难度 (0..3) 为客户端 N28 / 服务端 LocalDungeonCatalog 一致的副本难度：
    /// F4 (100003325) PVF [difficulty maze] 0 0 0 1 1，且 codenamegaebolg.cos 规定 1/2 阶段打吉赛尔 (Maze 0)、
    /// 3/4 阶段打盖波加四面本体 (Maze 1)，故 F4 的 3 阶段(2)->3、4 阶段(3)->4 确保双端统一加载 Maze 1。
    /// </summary>
    internal static byte ResolveGaeBolgEffectiveDungeonDifficulty(uint dungeonId, uint gaeBolgDifficulty)
    {
        uint clamped = Math.Min(gaeBolgDifficulty, 3u);
        if (dungeonId == GaeBolgStageDungeonIds[3])
        {
            return clamped switch
            {
                0u => 0,
                1u => 1,
                2u => 3,
                _ => 4
            };
        }
        return (byte)clamped;
    }

    internal static uint ComputeGaeBolgStageScore(int stageIndex, uint difficulty)
    {
        int diffIdx = (int)Math.Min(difficulty, 3u);
        return stageIndex == 3 ? GaeBolgStageScoresF4[diffIdx] : GaeBolgStageScoresF1To3[diffIdx];
    }

    private static bool AwardGaeBolgStageScoreLocked(CharacterState state, int stageIndex)
    {
        if (stageIndex is < 0 or > 3 || state.GaeBolgStageScored[stageIndex])
            return false;
        state.GaeBolgStageScored[stageIndex] = true;
        uint recorded = state.GaeBolgStageDiffs[stageIndex];
        uint stageDiff = recorded < GaeBolgUnselectedDifficulty
            ? recorded
            : state.GaeBolgDifficulty < GaeBolgUnselectedDifficulty
                ? state.GaeBolgDifficulty
                : 0u;
        state.GaeBolgStageDiffs[stageIndex] = stageDiff;
        state.GaeBolgTotalScore += ComputeGaeBolgStageScore(stageIndex, stageDiff);
        return true;
    }

    private static void EnsureGaeBolgAdviceCandidatesLocked(CharacterState state, int partySlot, int stageSlot, uint seed)
    {
        int slotIdx = Math.Clamp(partySlot, 0, 3);
        int candBase = slotIdx * 3;
        if (state.GaeBolgAdviceCandidateStages[slotIdx] == stageSlot
            && state.GaeBolgAdviceCandidates[candBase] is >= 1u and <= 36u
            && state.GaeBolgAdviceCandidates[candBase + 1] is >= 1u and <= 36u
            && state.GaeBolgAdviceCandidates[candBase + 2] is >= 1u and <= 36u)
        {
            return;
        }

        // 收集该队员本人已选卡 ID 及其排斥的低阶同战神卡
        var blockedIds = new HashSet<uint>();
        var blockedMeisterLower = new Dictionary<int, byte>();
        for (int i = 0; i < 3; i++)
        {
            int chosen = state.GaeBolgMemberAdviceIds12[candBase + i];
            if (chosen <= 0)
                continue;
            blockedIds.Add((uint)chosen);
            for (int j = 0; j < GaeBolgAdvicePool.Length; j++)
            {
                if (GaeBolgAdvicePool[j].Id == (uint)chosen && GaeBolgAdvicePool[j].MeisterGroup >= 0)
                {
                    int group = GaeBolgAdvicePool[j].MeisterGroup;
                    byte grade = GaeBolgAdvicePool[j].Grade;
                    if (!blockedMeisterLower.TryGetValue(group, out byte prev) || grade > prev)
                        blockedMeisterLower[group] = grade;
                    break;
                }
            }
        }

        uint rng = seed == 0 ? 0x9E3779B9u : seed;
        uint NextRand()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }

        var usedIds = new HashSet<uint>();
        var usedMeisterGroups = new HashSet<int>();
        for (int slot = 0; slot < 3; slot++)
        {
            // 按 PVF [meister advice grade rate] 抽品级，再按 [creation rate] 加权抽取无冲突真实卡
            uint roll = NextRand() % 1_000_000u;
            byte preferredGrade = roll < GaeBolgAdviceGradeWeights[0] ? (byte)0
                : roll < GaeBolgAdviceGradeWeights[0] + GaeBolgAdviceGradeWeights[1] ? (byte)1
                : roll < GaeBolgAdviceGradeWeights[0] + GaeBolgAdviceGradeWeights[1] + GaeBolgAdviceGradeWeights[2] ? (byte)2
                : (byte)3;

            uint picked = PickAdviceFromPool(preferredGrade, usedIds, usedMeisterGroups, blockedIds, blockedMeisterLower, NextRand)
                ?? PickAdviceFromPool(null, usedIds, usedMeisterGroups, blockedIds, blockedMeisterLower, NextRand)
                ?? (uint)(slot + 1);

            state.GaeBolgAdviceCandidates[candBase + slot] = picked;
            usedIds.Add(picked);
            for (int j = 0; j < GaeBolgAdvicePool.Length; j++)
            {
                if (GaeBolgAdvicePool[j].Id == picked && GaeBolgAdvicePool[j].MeisterGroup >= 0)
                {
                    usedMeisterGroups.Add(GaeBolgAdvicePool[j].MeisterGroup);
                    break;
                }
            }
        }

        state.GaeBolgAdviceCandidateStages[slotIdx] = stageSlot;
        state.GaeBolgAdviceHighlightedIndices[slotIdx] = 0;
    }

    private static uint? PickAdviceFromPool(
        byte? gradeFilter,
        HashSet<uint> usedIds,
        HashSet<int> usedMeisterGroups,
        HashSet<uint> blockedIds,
        Dictionary<int, byte> blockedMeisterLower,
        Func<uint> nextRand)
    {
        uint totalWeight = 0;
        for (int i = 0; i < GaeBolgAdvicePool.Length; i++)
        {
            var e = GaeBolgAdvicePool[i];
            if (gradeFilter is { } g && e.Grade != g)
                continue;
            if (usedIds.Contains(e.Id) || blockedIds.Contains(e.Id))
                continue;
            if (e.MeisterGroup >= 0)
            {
                if (usedMeisterGroups.Contains(e.MeisterGroup))
                    continue;
                if (blockedMeisterLower.TryGetValue(e.MeisterGroup, out byte maxGrade) && e.Grade <= maxGrade)
                    continue;
            }
            totalWeight += e.Weight;
        }
        if (totalWeight == 0)
            return null;

        uint target = nextRand() % totalWeight;
        uint acc = 0;
        for (int i = 0; i < GaeBolgAdvicePool.Length; i++)
        {
            var e = GaeBolgAdvicePool[i];
            if (gradeFilter is { } g && e.Grade != g)
                continue;
            if (usedIds.Contains(e.Id) || blockedIds.Contains(e.Id))
                continue;
            if (e.MeisterGroup >= 0)
            {
                if (usedMeisterGroups.Contains(e.MeisterGroup))
                    continue;
                if (blockedMeisterLower.TryGetValue(e.MeisterGroup, out byte maxGrade) && e.Grade <= maxGrade)
                    continue;
            }
            acc += e.Weight;
            if (target < acc)
                return e.Id;
        }
        return null;
    }

    private static void AssignGaeBolgStageSecurityDevicesLocked(CharacterState state, int stageIndex, uint difficulty, uint seed)
    {
        if (stageIndex is < 0 or > 3)
            return;

        // PVF [difficulty info]: diff 0/1 -> 1 个, diff 2 -> 2 个, diff 3 -> 3 个安全装置，12 槽对应 4 阶段 × 3 槽
        int activeCount = difficulty switch
        {
            0u or 1u => 1,
            2u => 2,
            _ => 3
        };
        int baseOffset = stageIndex * 3;
        var used = new HashSet<int>();
        for (int i = 0; i < state.GaeBolgSecurityDevices12.Length; i++)
        {
            if (i >= baseOffset && i < baseOffset + 3)
                continue;
            if (state.GaeBolgSecurityDevices12[i] >= 0)
                used.Add(state.GaeBolgSecurityDevices12[i]);
        }

        int startCursor = (int)(seed % (uint)GaeBolgSecurityDevicePool.Length);
        for (int k = 0; k < 3; k++)
        {
            if (k >= activeCount)
            {
                state.GaeBolgSecurityDevices12[baseOffset + k] = -1;
                continue;
            }

            int chosen = GaeBolgSecurityDevicePool[(startCursor + k) % GaeBolgSecurityDevicePool.Length];
            for (int step = 0; step < GaeBolgSecurityDevicePool.Length; step++)
            {
                int candidate = GaeBolgSecurityDevicePool[(startCursor + k + step) % GaeBolgSecurityDevicePool.Length];
                if (used.Add(candidate))
                {
                    chosen = candidate;
                    break;
                }
            }
            state.GaeBolgSecurityDevices12[baseOffset + k] = chosen;
        }
    }

    internal static ImmutableArray<(uint ItemId, uint Count)> BuildGaeBolgClearRewards(uint totalScore)
    {
        var items = ImmutableArray.CreateBuilder<(uint ItemId, uint Count)>(2);
        uint coreCount = 100u + (Math.Clamp(totalScore, 400u, 1100u) / 100u) * 20u;
        items.Add((GaeBolgEnergyCoreItemId, coreCount));
        if (totalScore >= 1100u)
            items.Add((GaeBolgSuperCoreBoxItemId, 3u));
        else if (totalScore >= 800u)
            items.Add((GaeBolgSuperCoreBoxItemId, 2u));
        else if (totalScore >= 600u)
            items.Add((GaeBolgSuperCoreBoxItemId, 1u));
        return items.ToImmutable();
    }

    private static bool IsTownOrSpecialLobbyReadyForMail(RouteContext context)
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

    private static async ValueTask FlushPendingGaeBolgRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<GaeBolgPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingGaeBolgRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<GaeBolgPendingReward>(state.PendingGaeBolgRewards.Count);
            while (state.PendingGaeBolgRewards.Count > 0)
                batch.Add(state.PendingGaeBolgRewards.Dequeue());
        }

        foreach (var reward in batch)
        {
            bool delivered = false;
            try
            {
                var ids = reward.Items.Where(i => i.ItemId != 0 && i.Count != 0).Select(i => i.ItemId).Distinct().ToArray();
                if (ids.Length > 0 && runtime.PrepareItems is { } prepare)
                {
                    lock (runtime.PrepareLock)
                        prepare(ids);
                }

                var now = runtime.Clock();
                var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                foreach (var (itemId, count) in reward.Items)
                {
                    if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                        continue;
                    attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                        tpl, count, now,
                        optionLevelRule: Client110LegionPreBakalModule.ResolveContentOptionLevelRule("gaebolg")));
                }

                if (attachments.Count > 0)
                {
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "代号：盖波加",
                        "代号：盖波加通关奖励",
                        $"恭喜完成代号：盖波加作战（总评分：{reward.TotalScore}），请查收能量核心奖励。",
                        Gold: 0,
                        attachments.ToImmutable());
                    uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
                    var res = await context.Session.SubmitAsync(
                        new LocalSystemMailCommand(reward.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                        token);
                    if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
                    {
                        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                        delivered = true;
                    }
                }
                else
                {
                    // 模板库不包含任何候选材料时直接结束本批次，避免死循环重入
                    delivered = true;
                }
            }
            catch (Exception)
            {
                delivered = false;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingGaeBolgRewards.Enqueue(reward);
            }
        }
    }

    private static async ValueTask FlushPendingMeisterRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<MeisterPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingMeisterRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<MeisterPendingReward>(state.PendingMeisterRewards.Count);
            while (state.PendingMeisterRewards.Count > 0)
                batch.Add(state.PendingMeisterRewards.Dequeue());
        }

        foreach (var reward in batch)
        {
            bool delivered = false;
            try
            {
                var ids = reward.Items.Where(i => i.ItemId != 0 && i.Count != 0).Select(i => i.ItemId).Distinct().ToArray();
                if (ids.Length > 0 && runtime.PrepareItems is { } prepare)
                {
                    lock (runtime.PrepareLock)
                        prepare(ids);
                }

                var now = runtime.Clock();
                var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                foreach (var (itemId, count) in reward.Items)
                {
                    if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                        continue;
                    attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                        tpl, count, now, optionLevelRule: null));
                }

                if (attachments.Count > 0)
                {
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "机械七战神实验室",
                        "机械七战神实验室通关奖励",
                        $"恭喜通关机械七战神实验室（击破领主：{reward.ClearedBossCount}/4），请查收材料奖励。",
                        Gold: 0,
                        attachments.ToImmutable());
                    uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
                    var res = await context.Session.SubmitAsync(
                        new LocalSystemMailCommand(reward.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                        token);
                    if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
                    {
                        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                        delivered = true;
                    }
                }
                else
                {
                    // 模板库不包含任何候选材料时直接结束本批次，避免死循环重入
                    delivered = true;
                }
            }
            catch (Exception)
            {
                delivered = false;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingMeisterRewards.Enqueue(reward);
            }
        }
    }

    private static byte[] BuildGaeBolgInfo(CharacterState state, uint now, uint myPartySlot = 0)
    {
        bool running = state.GaeBolgState is 2 or 6;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        if (running)
        {
            if (state.GaeBolgStartedAtUnix > 0)
            {
                elapsed = now >= state.GaeBolgStartedAtUnix ? now - state.GaeBolgStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
                deadline = state.GaeBolgStartedAtUnix + 1800u;
            }
            else
            {
                remain = 1800u;
                deadline = now + 1800u;
            }
        }

        ReadOnlySpan<int> stageSecurityDevices = state.GaeBolgStage is >= 0 and <= 3
            ? state.GaeBolgSecurityDevices12.AsSpan(state.GaeBolgStage * 3, 3)
            : [-1, -1, -1];

        return Client110AdvancedDungeonPackets.N2361GaeBolgInfo(
            stageIndex: state.GaeBolgStage,
            state: state.GaeBolgState,
            subState: state.GaeBolgSubState,
            remainTimeSec: remain,
            currentDifficulty: state.GaeBolgDifficulty,
            totalScore: state.GaeBolgTotalScore,
            extraScoreOrRank: -1,
            retryCount: state.GaeBolgRetryCount,
            myPartySlot: Math.Min(myPartySlot, 3u),
            enterDeadlineTs: deadline,
            elapsedTimeSec: elapsed,
            isStageCleared: (byte)(state.GaeBolgStageCleared ? 1 : 0),
            isSpecialBossActive: (byte)(state.GaeBolgHerzCleared ? 1 : 0),
            stageDifficulties: state.GaeBolgStageDiffs,
            activeSecurityDevices: stageSecurityDevices,
            memberAdviceIds12: state.GaeBolgMemberAdviceIds12);
    }

    private static bool IsGaeBolgHerzDead(LocalDungeonState run, LocalDungeonDefinition def)
    {
        if (run.DeadActors.IsEmpty)
            return false;
        var bossRoom = def.Rooms.FirstOrDefault(r => r.X == def.BossX && r.Y == def.BossY);
        if (bossRoom is null || bossRoom.Monsters.IsDefaultOrEmpty)
            return false;
        ushort first = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
        for (int i = 0; i < bossRoom.Monsters.Length; i++)
        {
            if (bossRoom.Monsters[i].Code == LocalDungeonCombatRules.GaeBolgHerzMonsterCode
                && run.DeadActors.Contains(checked((ushort)(first + i))))
            {
                return true;
            }
        }
        return false;
    }

    private static MeisterScopeMember? FindGaeBolgFameFailure(MeisterScope scope)
    {
        foreach (var member in scope.OnlineMembers)
        {
            var snapshot = member.Peer.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character
                || LocalActorProjection.ResolveClient110Fame(account, character, snapshot.Get<LocalAssetsSnapshot>()) < GaeBolgRequiredFame)
                return member;
        }
        return null;
    }

    private static async ValueTask<RouteResult> AnnounceGaeBolgFameFailureAsync(
        RouteContext context, ushort sequence, int memberSlot, CancellationToken token)
    {
        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence,
            LocalServerNoticePackets.Announcement($"队员名望不足，代号：盖波加需要冒险家名望 {GaeBolgRequiredFame:N0}。"), token);
        return new("Client110GaeBolgFameRejected", $"slot={memberSlot},required={GaeBolgRequiredFame}");
    }

    private static uint DeterministicSemiDraw(string seedKey, int step, uint modulus)
    {
        if (modulus <= 1)
            return 0u;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{seedKey}:{step}"));
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) % modulus;
    }

    private static uint RollSemiWeighted(string seedKey, ref int step, ReadOnlySpan<(uint Weight, uint Value)> table)
    {
        uint total = 0;
        foreach (var (w, _) in table)
            total += w;
        uint draw = DeterministicSemiDraw(seedKey, step++, total);
        uint acc = 0;
        foreach (var (w, v) in table)
        {
            acc += w;
            if (draw < acc)
                return v;
        }
        return table[^1].Value;
    }

    /// <summary>
    /// 贵族机要：暮色 PVF 词条等级规则（randomoptiondropvalue.etc gid=27）：
    /// - 普通(0): c0 33~43（强化券 c3 保底 38）；
    /// - 冒险(1): c1 43~57（强化券 c4 保底 48）；
    /// - 勇士(2): c2 55~70（强化券 c5 保底 60）。
    /// </summary>
    public static LocalClient110OptionLevelRule ResolveNoblesseSemiOptionLevelRule(int difficulty, bool usedEnhancedTicket = false)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        return new LocalClient110OptionLevelRule(27, 4, usedEnhancedTicket ? 3 + diff : diff);
    }

    /// <summary>
    /// 按 110CN 真实 PVF 结算包 10339730/10339733/10339736 & 10339732/10339735/10339738 [booster info]
    /// 构建「贵族机要：暮色」分难度通关奖励（黑暗之眼储能器 ×10、金绿柱石、风暴逆鳞普通入场券、概率卡片，
    /// 以及强化入场券额外高词条 105 史诗 / 博尔特脚本自毁史诗补偿）。
    /// </summary>
    public static ImmutableArray<(uint ItemId, uint Count, bool UseEnhancedOptionRule)> BuildNoblesseSemiClearRewards(
        int difficulty,
        string seedKey,
        bool usedEnhancedTicket = false,
        bool compensateVoltEpic = false,
        Client110LegionEquipmentRewardPool? equipmentPool = null)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        int step = 0;
        var items = ImmutableArray.CreateBuilder<(uint ItemId, uint Count, bool UseEnhancedOptionRule)>(7);

        // 1. 黑暗之眼储能器 (10333178) & 高效黑暗之眼储能器 (10333179)（PVF 原版权重 ×10 倍率）：
        //    普通: 1(30%)/2(70%)；冒险: 2(90%)/3(10%)；勇士: 2(20%)/3(80%)
        uint baseDarkEye = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(3000u, 1u), (7000u, 2u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(9000u, 2u), (1000u, 3u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(2000u, 2u), (8000u, 3u)])
        };
        uint effDarkEye = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(3000u, 1u), (7000u, 2u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(9000u, 2u), (1000u, 3u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(2000u, 2u), (8000u, 3u)])
        };
        items.Add((Client110NoblesseCodeModule.DarkEyeBatteryItemId, baseDarkEye * Client110NoblesseCodeModule.DarkEyeBatteryMultiplier, false));
        items.Add((Client110NoblesseCodeModule.EfficientDarkEyeBatteryItemId, effDarkEye * Client110NoblesseCodeModule.DarkEyeBatteryMultiplier, false));

        // 2. 风暴逆鳞 (普通) 入场券 (10348586) × 1
        items.Add((Client110NoblesseCodeModule.StormWrathNormalTicketItemId, 1u, false));

        // 3. 金绿柱石 (10327283)（严格对齐 10339732/10339735/10339738 PVF 权重）
        uint berylCount = diff switch
        {
            0 => RollSemiWeighted(seedKey, ref step, [(90361u, 50u), (6024u, 500u), (3614u, 1250u)]),
            1 => RollSemiWeighted(seedKey, ref step, [(60241u, 50u), (30120u, 100u), (5120u, 500u), (3313u, 1250u), (1205u, 2500u)]),
            _ => RollSemiWeighted(seedKey, ref step, [(60241u, 50u), (18072u, 100u), (12048u, 150u), (4819u, 500u), (3012u, 1250u), (1205u, 2500u), (602u, 5000u)])
        };
        items.Add((Client110NoblesseCodeModule.GoldenBerylItemId, berylCount, false));

        // 4. 贵族机要怪物卡片概率（15% 神器卡 / 3% 传说卡破坏之王后）
        uint cardRoll = DeterministicSemiDraw(seedKey, step++, 10_000u);
        if (cardRoll < 300u)
            items.Add((Client110NoblesseCodeModule.NoblesseLegendCardItemId, 1u, false));
        else if (cardRoll < 1800u)
            items.Add((Client110NoblesseCodeModule.NoblesseRareCardItemIds[(int)DeterministicSemiDraw(seedKey, step++, (uint)Client110NoblesseCodeModule.NoblesseRareCardItemIds.Length)], 1u, false));

        // 5. 消耗「强化之贵族机要 : 暮色」入场券：额外必得 1 件高词条 105 史诗/自定义史诗
        if (usedEnhancedTicket)
        {
            uint enhancedEpic = Client110NoblesseCodeModule.RollNoblesseBoardEpicItemId(
                diff, Client110NoblesseCodeModule.FinalBossDungeonId, $"{seedKey}:enhanced", preferCustom: true, equipmentPool);
            items.Add((enhancedEpic, 1u, true));
        }

        // 6. 若博尔特MX-3 (map 100008790) 走脚本自毁零地面掉落路径：按暮色领主爆率补偿 1 次 105 史诗 Roll
        if (compensateVoltEpic)
        {
            uint voltChance = diff switch { 0 => 3500u, 1 => 4500u, _ => 5500u };
            if (DeterministicSemiDraw(seedKey, step++, 10_000u) < voltChance)
            {
                uint voltEpic = Client110NoblesseCodeModule.RollNoblesseBoardEpicItemId(
                    diff, 400001974u, $"{seedKey}:volt", preferCustom: false, equipmentPool);
                items.Add((voltEpic, 1u, false));
            }
        }

        return items.ToImmutable();
    }

    private static byte[] BuildNoblesseSemiInfo(CharacterState state, int? stateOverride, uint now, uint? remainTimeOverride = null, uint subStateOverride = 0u)
    {
        int effectiveState = stateOverride ?? state.NoblesseSemiState;
        uint elapsed = 0u;
        uint remain = 0u;
        uint deadline = 0u;
        // DNF.exe 0x140e5652f..0x140e5655e 实证：
        // N2325[+0x10] 是「恢复时间」惩罚截止 Unix 时间戳，若 != 0 且 state==2 会触发恢复惩罚计时器并禁止进图；正常作战必须为 0！
        if (remainTimeOverride is { } overrideRemain)
        {
            remain = overrideRemain;
            elapsed = 0u;
        }
        else if (effectiveState is 1 or 2)
        {
            if (state.NoblesseSemiStartedAtUnix > 0 && effectiveState == 2)
            {
                elapsed = now >= state.NoblesseSemiStartedAtUnix ? now - state.NoblesseSemiStartedAtUnix : 0u;
                remain = elapsed >= 1800u ? 0u : 1800u - elapsed;
            }
            else
            {
                remain = 1800u;
                elapsed = 0u;
            }
        }

        return Client110AdvancedDungeonPackets.N2325NoblesseSemiInfo(
            state: effectiveState,
            subState: subStateOverride,
            elapsedOrRemainSec: remain,
            extraParam: elapsed,
            enterDeadlineTs: deadline,
            gridNodes: state.NoblesseSemiNodes.ToArray());
    }

    private static async ValueTask CommitNoblesseSemiClearRewardsAsync(
        MeisterScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var semiState = scope.State;
        lock (semiState.SyncRoot)
        {
            if (semiState.NoblesseSemiRewardGranted)
                return;
            semiState.NoblesseSemiRewardGranted = true;
        }
        // 贵族机要：暮色 (100003315) 通关奖励已统一并入官方 4 选 1 真实翻牌 (Client110AdvancedClearCardPlanner / N35 + C71)，
        // 此处仅推进幂等标记并刷新周次统计，杜绝与翻牌重复双发。
        await RecordWeeklyUsageAndRefreshAsync(scope, senderContext, sequence, runtime, NoblesseSemiDungeonId, isRewardClear: true, token);
    }

    private static async ValueTask HandleNoblesseSemiExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        bool wasCleared,
        RuntimeState runtime,
        uint now,
        CancellationToken token)
    {
        var semiState = scope.State;
        if (wasCleared)
            await CommitNoblesseSemiClearRewardsAsync(scope, context, sequence, runtime, now, token);

        byte[]? info = null;
        lock (semiState.SyncRoot)
        {
            bool alreadyClearedEnded = wasCleared
                && semiState.NoblesseSemiState == SemiRaidEndState
                && semiState.Active == ActiveKind.None;
            semiState.NoblesseSemiEnteredDungeon = false;
            semiState.Active = ActiveKind.None;
            if (wasCleared)
            {
                semiState.NoblesseSemiState = SemiRaidEndState;
                for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                    semiState.NoblesseSemiNodes[i] = semiState.NoblesseSemiNodes[i] with { Cleared = 1 };
                if (!alreadyClearedEnded)
                    info = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidClearSubState);
            }
            else
            {
                semiState.NoblesseSemiState = SemiRaidEndState;
                info = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
            }
        }

        if (info is not null)
        {
            await BroadcastNoticesAsync(scope, context, sequence,
                [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info)], token);
        }
    }

    private static async ValueTask FlushPendingNoblesseSemiRewardsAsync(
        RouteContext context,
        ushort sequence,
        CharacterState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates)
            return;

        List<NoblesseSemiPendingReward>? batch = null;
        lock (state.SyncRoot)
        {
            if (state.PendingNoblesseSemiRewards.Count == 0 || !IsTownOrSpecialLobbyReadyForMail(context))
                return;
            batch = new List<NoblesseSemiPendingReward>(state.PendingNoblesseSemiRewards.Count);
            while (state.PendingNoblesseSemiRewards.Count > 0)
                batch.Add(state.PendingNoblesseSemiRewards.Dequeue());
        }

        foreach (var reward in batch)
        {
            bool delivered = false;
            try
            {
                var ids = reward.Items.Where(i => i.ItemId != 0 && i.Count != 0).Select(i => i.ItemId).Distinct().ToArray();
                if (ids.Length > 0 && runtime.PrepareItems is { } prepare)
                {
                    lock (runtime.PrepareLock)
                        prepare(ids);
                }

                var now = runtime.Clock();
                var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                int eqIdx = 0;
                foreach (var (itemId, count, useEnhancedRule) in reward.Items)
                {
                    if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } tpl)
                        continue;
                    if (tpl.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                    {
                        var optRule = ResolveNoblesseSemiOptionLevelRule(reward.Difficulty, useEnhancedRule);
                        int localIdx = eqIdx++;
                        uint qSeed = DeterministicSemiDraw($"{reward.DeliveryKey}:q:{localIdx}", 0, 999_999_998u) + 1u;
                        ulong OptRoll(ulong bound)
                            => bound <= 1 ? 0 : DeterministicSemiDraw($"{reward.DeliveryKey}:opt:{localIdx}", 0, (uint)Math.Min(bound, uint.MaxValue)) % bound;
                        attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                            tpl, 1u, now, qSeed, optRule, random: OptRoll));
                    }
                    else
                    {
                        uint stackLimit = Math.Max(1u, tpl.StackLimit);
                        uint remaining = count;
                        while (remaining > 0)
                        {
                            uint take = Math.Min(remaining, stackLimit);
                            attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(tpl, take, now, optionLevelRule: null));
                            remaining -= take;
                        }
                    }
                }

                if (attachments.Count > 0)
                {
                    string diffLabel = reward.Difficulty switch { 0 => "普通", 1 => "冒险", _ => "勇士" };
                    var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    var draft = new LocalSystemMailDraft(
                        "贵族机要：暮色",
                        $"贵族机要：暮色({diffLabel})通关奖励",
                        $"恭喜通关贵族机要：暮色（击破领主：{reward.ClearedLordCount}/4），请查收通关结算奖励。",
                        Gold: 0,
                        attachments.ToImmutable());
                    uint createdUnix = checked((uint)Math.Clamp(now.ToUnixTimeSeconds(), 1, uint.MaxValue));
                    var res = await context.Session.SubmitAsync(
                        new LocalSystemMailCommand(reward.DeliveryKey, draft, createdUnix, PreferDirectBag: true),
                        token);
                    if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
                    {
                        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                        delivered = true;
                    }
                }
                else
                {
                    delivered = true;
                }
            }
            catch (Exception)
            {
                delivered = false;
            }

            if (!delivered)
            {
                lock (state.SyncRoot)
                    state.PendingNoblesseSemiRewards.Enqueue(reward);
            }
        }
    }

    private static async ValueTask<bool> TryChargeAdvancedEntryAsync(
        MeisterScope scope,
        RouteContext context,
        WirePacket packet,
        RuntimeState runtime,
        string contentCode,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        CancellationToken token)
    {
        var (success, _) = await TryChargeAdvancedEntryWithTicketsAsync(
            scope, context, packet, runtime, contentCode, contentName, fatigueCost, optionalTickets, freeFatigueTickets, token);
        return success;
    }

    private static async ValueTask<(bool Success, List<(string Account, ushort CharacterId, uint ConsumedTicketId)> ChargedTickets)> TryChargeAdvancedEntryWithTicketsAsync(
        MeisterScope scope,
        RouteContext context,
        WirePacket packet,
        RuntimeState runtime,
        string contentCode,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        CancellationToken token,
        ImmutableArray<uint> priorityTickets = default)
    {
        var targets = new List<Client110EndgameEntryCostHelper.MemberTarget>(scope.OnlineMembers.Count);
        foreach (var member in scope.OnlineMembers)
        {
            var acc = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            string accountName = acc?.Account ?? "";
            ushort cid = acc?.Selected?.Id ?? (ushort)Math.Clamp(member.CharId, 0u, ushort.MaxValue);
            string charName = acc?.Selected?.Name ?? $"角色{cid}";
            targets.Add(new(
                member.Peer,
                accountName,
                cid,
                charName,
                member.Peer.Session.Id == context.Session.Id ? packet.Sequence : (ushort)0));
        }

        var charge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            targets,
            deliveryKeyPrefix: $"adv:{contentCode}:{Guid.NewGuid():N}",
            contentName: contentName,
            fatigueCost: fatigueCost,
            requiredTickets: default,
            optionalTickets: optionalTickets,
            freeFatigueTickets: freeFatigueTickets,
            missingTicketAnnouncementSuffix: null,
            now: runtime.Clock(),
            token: token,
            priorityTickets: priorityTickets);

        if (!charge.Success)
        {
            // DNF.exe 实证：全部 6 个半团本 Start(1986/2007/2083/2095/2129/2131) 失败分支均期望 23B AckSemiRaidStartFailure，
            // 未知之森期望 39B AckUnknownForestStartFailure，绝不可发 3B 通用错包。
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                BuildStartFailureAck(packet.Opcode, 4, failedPartySlot: 0), token);
            if (!string.IsNullOrWhiteSpace(charge.FailureAnnouncement))
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(charge.FailureAnnouncement), token);
            }
            return (false, charge.ChargedTickets);
        }
        return (true, charge.ChargedTickets);
    }
}
