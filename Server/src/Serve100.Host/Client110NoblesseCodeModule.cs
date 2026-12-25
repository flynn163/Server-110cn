using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN M2 原版「贵族机要」(NoblesseCode，Channel 80 / Town 141 / Gate 325)
/// 全套 4 人小队棋盘战棋服务端状态机与路由模块：
/// - 完整接管 C1992..C2006 (15 个 C2S) 与 N2184..N2191 (8 个 S2C Notice)；
/// - 原生支持 1~4 人小队（单人 1 角色进入频道自动预填 Team 0，无任何假队友即可走通建房→开局→48 格棋盘→事件/35 张真实副本战斗→最终 Boss 400001978→战利品分配结算全流程）；
/// - 仅在 Channel 80 或处于贵族机要 35 张棋盘副本内时介入，其余频道与 100 级完全透传零回归。
/// </summary>
public static partial class Client110NoblesseCodeModule
{
    public const ushort ChannelId = 80;
    public const ushort TownId = 141;
    public const ushort WaitingArea = 2; // 实证 NoblesseCode.etc [waiting area] 141 2 & 0x15d5120 硬校验
    public const ushort GateId = 325;
    public const byte DefaultServerId = 1;
    public const uint FinalBossDungeonId = 400001978u;
    public const int FinalBossAreaIndex = 47;

    private const ushort LobbyX = 565;
    private const ushort LobbyY = 234;
    private const ushort WaitingX = 25;   // 实证 DNF.exe 0x15d56cf (0x19)
    private const ushort WaitingY = 218;  // 实证 DNF.exe 0x15d56d5 (0xda)
    private const int MoveHpRecovery = 30_000; // 3% (百万分比)
    private const int MoveMpRecovery = 50_000; // 5% (百万分比)

    private static readonly ushort[] OwnedOpcodes =
    [
        Client110NoblesseCodePackets.SetTeamOpcode,               // 1992
        Client110NoblesseCodePackets.UpdateCharacsOpcode,         // 1993
        Client110NoblesseCodePackets.CreateRoomOpcode,            // 1994
        Client110NoblesseCodePackets.ChangeDifficultyOpcode,      // 1995
        Client110NoblesseCodePackets.StartOpcode,                 // 1996
        Client110NoblesseCodePackets.RejoinOpcode,                // 1997
        Client110NoblesseCodePackets.MoveAreaOpcode,              // 1998
        Client110NoblesseCodePackets.SearchOpcode,                // 1999
        Client110NoblesseCodePackets.BehaviorOpcode,              // 2000
        Client110NoblesseCodePackets.SyncHpMpOpcode,              // 2001
        Client110NoblesseCodePackets.GiveUpOpcode,                // 2002
        Client110NoblesseCodePackets.MovieSkipOpcode,             // 2003
        Client110NoblesseCodePackets.DivideRewardOpcode,          // 2004
        Client110NoblesseCodePackets.SyncExpandOpcode,            // 2005
        Client110NoblesseCodePackets.RewardMemberInventoryOpcode  // 2006
    ];

    private static readonly ushort[] WrappedOpcodes = [4, 35, 42, 72, 120, 143];

    /// <summary>全部 48 格棋盘后继邻接表（严格源自真实 NoblesseCode.etc [moveable area]）。</summary>
    internal static readonly int[][] BoardAdjacency =
    [
        [-1, 1, -1],   // 0 (P0 起点)
        [2, -1, 3],    // 1
        [-1, -1, 4],   // 2
        [4, -1, -1],   // 3
        [5, 6, 7],     // 4
        [-1, 8, -1],   // 5
        [8, 11, -1],   // 6
        [-1, 9, -1],   // 7
        [-1, 10, -1],  // 8 (P0 Boss 400001974)
        [-1, 12, -1],  // 9
        [-1, -1, 14],  // 10 (P1)
        [-1, 14, -1],  // 11
        [-1, 13, -1],  // 12
        [14, 16, -1],  // 13
        [15, 17, -1],  // 14
        [-1, 18, -1],  // 15
        [17, 21, -1],  // 16
        [-1, 20, 21],  // 17
        [-1, 19, 20],  // 18
        [-1, 22, -1],  // 19
        [22, -1, 23],  // 20 (P1 Boss 400001975)
        [-1, 23, -1],  // 21
        [-1, 24, 25],  // 22 (P2)
        [-1, 26, -1],  // 23
        [-1, -1, 27],  // 24
        [-1, 27, -1],  // 25
        [27, 28, -1],  // 26
        [29, -1, 28],  // 27
        [-1, 30, -1],  // 28
        [-1, 31, 30],  // 29
        [31, -1, 32],  // 30
        [-1, 33, -1],  // 31 (P2 Boss 400001976)
        [-1, 34, -1],  // 32
        [-1, -1, 35],  // 33 (P3)
        [35, -1, -1],  // 34
        [36, -1, 37],  // 35
        [-1, 38, -1],  // 36
        [-1, 39, -1],  // 37
        [-1, -1, 40],  // 38
        [40, -1, -1],  // 39
        [41, -1, 42],  // 40
        [-1, 43, -1],  // 41
        [-1, 44, -1],  // 42
        [-1, -1, 45],  // 43 (P3 Boss 400001977)
        [45, -1, -1],  // 44
        [-1, 46, -1],  // 45
        [-1, 47, -1],  // 46 (P4 事件)
        [-1, -1, -1]   // 47 (P4 Final Boss 400001978)
    ];

    /// <summary>全部 35 个棋盘战斗节点 PassiveObjID -> DungeonID 精确映射。</summary>
    internal static readonly ImmutableDictionary<int, uint> PassiveObjectToDungeon = new Dictionary<int, uint>
    {
        // P0 泽尔
        [490021452] = 400001974u, // Boss
        [490021459] = 400001979u, // Named
        [490021462] = 400001991u, // Normal
        [490021463] = 400001992u,
        [490021464] = 400001993u,
        [490021456] = 400002003u, // Mission
        [490021457] = 400002004u,
        [490021458] = 400002005u,
        // P1 洛克伦
        [490021465] = 400001975u, // Boss
        [490021472] = 400001982u, // Named
        [490021473] = 400001983u,
        [490021475] = 400001994u, // Normal
        [490021476] = 400001995u,
        [490021477] = 400001996u,
        [490021469] = 400002006u, // Mission
        [490021471] = 400002008u,
        // P2 治安局
        [490021478] = 400001976u, // Boss
        [490021485] = 400001985u, // Named
        [490021486] = 400001986u,
        [490021488] = 400001997u, // Normal
        [490021489] = 400001998u,
        [490021490] = 400001999u,
        [490021482] = 400002009u, // Mission
        [490021483] = 400002065u,
        [490021484] = 400002011u,
        // P3 雪原
        [490021491] = 400001977u, // Boss
        [490021498] = 400001988u, // Named
        [490021499] = 400001989u,
        [490021501] = 400002000u, // Normal
        [490021502] = 400002001u,
        [490021503] = 400002002u,
        [490021495] = 400002012u, // Mission
        [490021496] = 400002013u,
        [490021497] = 400002014u,
        // P4 女王区
        [490021504] = 400001978u  // Final Boss
    }.ToImmutableDictionary();

    private static readonly (int NodeType, int ContentIndex)[][] PhaseNodePools =
    [
        // P0 泽尔 (areas 1..9, 除 8=Boss)
        [
            (3, 490021462), (4, 0), (3, 490021463), (2, 490021459),
            (5, 490021456), (4, 4), (3, 490021464), (5, 490021457)
        ],
        // P1 洛克伦 (areas 10..21, 除 20=Boss)
        [
            (3, 490021475), (4, 2), (2, 490021472), (5, 490021469),
            (3, 490021476), (4, 6), (2, 490021473), (3, 490021477),
            (5, 490021471), (4, 16), (4, 10)
        ],
        // P2 治安局 (areas 22..32, 除 31=Boss)
        [
            (3, 490021488), (4, 12), (2, 490021485), (5, 490021482),
            (3, 490021489), (4, 20), (2, 490021486), (5, 490021483),
            (3, 490021490), (5, 490021484)
        ],
        // P3 雪原 (areas 33..45, 除 43=Boss)
        [
            (3, 490021501), (4, 14), (2, 490021498), (5, 490021495),
            (3, 490021502), (4, 23), (2, 490021499), (5, 490021496),
            (3, 490021503), (4, 8), (5, 490021497), (4, 20)
        ]
    ];

    // -------------------------------------------------------------------------
    // 110CN 真实 Script.pvf 奖励与战利品表（严格对齐 10327119/10327121/10327123.stk、
    // noblessecode.etc [reward slot]、randomoptiondropvalue.etc gid=28 与 customroutingway.etc）
    // -------------------------------------------------------------------------
    public const uint DarkEyeBatteryItemId = 10333178u;          // 黑暗之眼储能器（×10 倍率，与其他 110 高级本一致）
    public const uint EfficientDarkEyeBatteryItemId = 10333179u; // 高效黑暗之眼储能器（×10 倍率）
    public const uint DarkEyeBatteryMultiplier = 10u;
    public const uint FlawlessGoldenBerylItemId = 10327286u;     // 无瑕的金绿柱石
    public const uint GoldenBerylItemId = 10327283u;             // 金绿柱石（账号绑定）
    public const uint StormWrathNormalTicketItemId = 10348586u;  // 风暴逆鳞 (普通) 入场券
    public const uint NoblesseLegendCardItemId = 10326831u;      // 破坏之王后 传说卡片

    public static readonly ImmutableArray<uint> NoblesseRareCardItemIds =
    [
        10326805u, // 博尔特MX-3 卡片
        10326807u, // 狂人锐珂 卡片
        10326813u  // 破坏之国王 卡片
    ];

    /// <summary>110CN Script.pvf customroutingway.etc 贵族机要 16 件固有 105 史诗。</summary>
    public static readonly ImmutableArray<uint> NoblesseExclusiveEpicIds =
    [
        100070938u, // 守护之王者铠甲 (破坏之王后)
        100313312u, // 永恒的心愿 (破坏之王后)
        100251009u, // 告别过去的前进 (破坏之王后)
        100220883u, // 永眠前的准备 (破坏之王后)
        100260997u, // 超界次元 (破坏之王后)
        100353870u, // 忘却之记载 (破坏之王后)
        100301579u, // 温柔的旋律 (博尔特MX-3)
        100220859u, // 静谧的星光腰带 (破坏之国王)
        100345704u, // 空战型 : 战术螺旋桨无人机 (狂人锐珂)
        100120914u, // 高科技战术护腿 (路巴特·多斯塔)
        100313289u, // 电离掌控手镯 (暗影莫斯利)
        100270877u, // 大地的践踏短靴 (暗影莫斯利)
        100390756u, // 黄昏殿堂 (钢铁薇薇安)
        100323173u, // 雷达战网戒指 (巴斯克维尔)
        100170860u, // 远古之法则护肩 (路易斯/保尔森)
        100353844u  // 未知的黄金石碑 (洗礼者约翰)
    ];

    private static readonly ImmutableDictionary<uint, ImmutableArray<uint>> BossExclusiveEpics =
        new Dictionary<uint, ImmutableArray<uint>>
        {
            [400001974u] = [100301579u],
            [400001975u] = [100220859u],
            [400001976u] = [100345704u],
            [400001977u] = [100120914u],
            [400001978u] = [100070938u, 100313312u, 100251009u, 100220883u, 100260997u, 100353870u],
            [400001982u] = [100270877u, 100313289u],
            [400001983u] = [100390756u],
            [400001985u] = [100323173u],
            [400001988u] = [100170860u],
            [400001989u] = [100353844u]
        }.ToImmutableDictionary();

    private static uint DeterministicDraw(string seedKey, int step, uint modulus)
    {
        if (modulus <= 1)
            return 0u;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{seedKey}:{step}"));
        uint value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hash);
        return value % modulus;
    }

    private static uint RollWeighted(string seedKey, ref int step, ReadOnlySpan<(uint Weight, uint Value)> table)
    {
        uint total = 0;
        foreach (var (w, _) in table)
            total += w;
        uint draw = DeterministicDraw(seedKey, step++, total);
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
    /// 原版贵族机要 PVF 词条等级规则（randomoptiondropvalue.etc gid=28）：
    /// - 普通(0): c0 21~46（强化券 c3 保底 36）；
    /// - 冒险(1): c1 31~56（强化券 c4 保底 46）；
    /// - 勇士(2): c2 41~66（强化券 c5 保底 56）。
    /// </summary>
    public static LocalClient110OptionLevelRule ResolveNoblesseOptionLevelRule(int difficulty, bool usedEnhancedTicket = false)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        return new LocalClient110OptionLevelRule(28, 4, usedEnhancedTicket ? 3 + diff : diff);
    }

    /// <summary>
    /// 按真实 PVF customroutingway.etc 与 105 史诗池抽取贵族机要战利品装备：
    /// 普通(0) 产固有+固定 105 史诗；冒险(1)/勇士(2) 额外解锁自定义 105 史诗。
    /// </summary>
    public static uint RollNoblesseBoardEpicItemId(
        int difficulty,
        uint dungeonId,
        string seedKey,
        bool preferCustom = false,
        Client110LegionEquipmentRewardPool? equipmentPool = null)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        int step = 0;
        var pool = equipmentPool ?? Client110LegionEquipmentRewardPool.Default;

        // 冒险/勇士解锁自定义史诗（强化券或高难度提升自定义占比）
        if (diff >= 1 && !pool.CustomEpics.IsDefaultOrEmpty)
        {
            uint customShare = preferCustom ? 5500u : diff >= 2 ? 2800u : 1800u;
            if (DeterministicDraw(seedKey, step++, 10_000u) < customShare)
                return pool.CustomEpics[(int)DeterministicDraw(seedKey, step++, (uint)pool.CustomEpics.Length)];
        }

        // 60% 优先命中当前领主/绿名专属固有 105 史诗或贵族机要 16 件固有 105 史诗
        if (DeterministicDraw(seedKey, step++, 10_000u) < 6000u)
        {
            if (dungeonId != 0 && BossExclusiveEpics.TryGetValue(dungeonId, out var bossPool) && !bossPool.IsDefaultOrEmpty)
                return bossPool[(int)DeterministicDraw(seedKey, step++, (uint)bossPool.Length)];
            return NoblesseExclusiveEpicIds[(int)DeterministicDraw(seedKey, step++, (uint)NoblesseExclusiveEpicIds.Length)];
        }

        if (!pool.FixedEpics.IsDefaultOrEmpty)
            return pool.FixedEpics[(int)DeterministicDraw(seedKey, step++, (uint)pool.FixedEpics.Length)];

        return NoblesseExclusiveEpicIds[(int)DeterministicDraw(seedKey, step++, (uint)NoblesseExclusiveEpicIds.Length)];
    }

    /// <summary>
    /// 按 110CN 真实 PVF 结算包 10327119(普通) / 10327121(冒险) / 10327123(勇士) [booster info]
    /// 构建原版贵族机要最终通关结算材料与概率卡片（黑暗之眼储能器沿用服内 ×10 倍率）。
    /// </summary>
    public static ImmutableArray<(uint ItemId, uint Count)> BuildNoblesseClearMaterials(int difficulty, string seedKey)
    {
        int diff = Math.Clamp(difficulty, 0, 2);
        int step = 0;
        var items = ImmutableArray.CreateBuilder<(uint ItemId, uint Count)>(6);

        // 1. 黑暗之眼储能器 (10333178)：普通 6 / 冒险 7 / 勇士 9 (×10)
        uint baseDarkEye = diff switch { 0 => 6u, 1 => 7u, _ => 9u };
        items.Add((DarkEyeBatteryItemId, baseDarkEye * DarkEyeBatteryMultiplier));

        // 2. 高效黑暗之眼储能器 (10333179)：普通 6(88%)/7(12%)、冒险 7(28.88%)/8(71.12%)、勇士 8(65.6%)/9(34.4%) (×10)
        uint effDarkEye = diff switch
        {
            0 => RollWeighted(seedKey, ref step, [(8800u, 6u), (1200u, 7u)]),
            1 => RollWeighted(seedKey, ref step, [(2888u, 7u), (7112u, 8u)]),
            _ => RollWeighted(seedKey, ref step, [(6560u, 8u), (3440u, 9u)])
        };
        items.Add((EfficientDarkEyeBatteryItemId, effDarkEye * DarkEyeBatteryMultiplier));

        // 3. 无瑕的金绿柱石 (10327286) 与金绿柱石 (10327283)：普通 2 轮 / 冒险 4 轮 / 勇士 8 轮
        int berylRolls = diff switch { 0 => 2, 1 => 4, _ => 8 };
        ReadOnlySpan<(uint Weight, uint Value)> flawlessTable = [(1350u, 2u), (2500u, 3u), (4000u, 4u), (2000u, 5u), (100u, 20u), (50u, 36u)];
        ReadOnlySpan<(uint Weight, uint Value)> berylTable = [(2900u, 1u), (5600u, 2u), (1350u, 3u), (100u, 10u), (50u, 18u)];
        uint flawlessTotal = 0;
        uint berylTotal = 0;
        for (int r = 0; r < berylRolls; r++)
        {
            flawlessTotal += RollWeighted(seedKey, ref step, flawlessTable);
            berylTotal += RollWeighted(seedKey, ref step, berylTable);
        }
        items.Add((FlawlessGoldenBerylItemId, flawlessTotal));
        items.Add((GoldenBerylItemId, berylTotal));

        // 4. 风暴逆鳞 (普通) 入场券 (10348586) × 1
        items.Add((StormWrathNormalTicketItemId, 1u));

        // 5. 概率额外产出贵族机要怪物卡片（10327229 / 10327259）
        uint cardRoll = DeterministicDraw(seedKey, step++, 10_000u);
        if (cardRoll < 300u)
            items.Add((NoblesseLegendCardItemId, 1u));
        else if (cardRoll < 1800u)
            items.Add((NoblesseRareCardItemIds[(int)DeterministicDraw(seedKey, step++, (uint)NoblesseRareCardItemIds.Length)], 1u));

        return items.ToImmutable();
    }

    private sealed class BoardSessionState
    {
        public readonly object SyncRoot = new();
        public bool HydratedFromStore;
        public LocalCommerceOwnerScope? HydratedOwner;
        public bool PendingVictorySave;
        public Guid RewardRunId;
        public int SelectedTeamIndex = 0;
        public readonly Client110NoblesseMemberKey[][] Teams = CreateEmptyTeams();
        public readonly Client110NoblesseRewardSlot[] RewardSlots =
        [
            Client110NoblesseRewardSlot.Empty,
            Client110NoblesseRewardSlot.Empty,
            Client110NoblesseRewardSlot.Empty,
            Client110NoblesseRewardSlot.Empty
        ];
        public readonly List<(uint ItemId, uint Count, byte[] Wire188)> LootItems = [];

        public int RoomState = 4; // 0=开场动画, 1=棋盘进行, 2=结算动画, 3=战利品分配, 4=空闲
        public int Difficulty = 0;
        public int StateTimestamp = 0;
        public bool LastRunSucceeded;
        public bool UsedEnhancedTicket;
        public uint RunCounter;
        public int CurrentAreaIndex = 0;
        public int ActiveMemberIndex = 0;
        public bool InDungeonCombat;
        public bool PendingTownBoardRefresh;
        public uint ActiveDungeonId;
        public int RewardDeliverySequence;
        public readonly Client110NoblesseAreaInfo[] Areas = new Client110NoblesseAreaInfo[48];
        public bool BoardInitialized;
        public readonly Client110NoblesseRoomMember[] Members =
        [
            Client110NoblesseRoomMember.Empty,
            Client110NoblesseRoomMember.Empty,
            Client110NoblesseRoomMember.Empty,
            Client110NoblesseRoomMember.Empty
        ];
        public readonly List<Client110NoblesseBuffEntry> Buffs = [];

        public bool AnyAliveMember()
        {
            for (int i = 0; i < 4; i++)
            {
                if (Members[i].ServerId != 0 && Members[i].CharacNo >= 0 && Members[i].IsDeadOrDisabled == 0)
                    return true;
            }
            return false;
        }

        public Client110NoblesseMemberKey[] SnapshotMemberKeys()
        {
            var keys = new Client110NoblesseMemberKey[4];
            for (int i = 0; i < 4; i++)
            {
                keys[i] = Members[i].ServerId != 0 && Members[i].CharacNo >= 0
                    ? new Client110NoblesseMemberKey(Members[i].ServerId, Members[i].MId, Members[i].CharacNo)
                    : Client110NoblesseMemberKey.Empty;
            }
            return keys;
        }

        private static Client110NoblesseMemberKey[][] CreateEmptyTeams()
        {
            var teams = new Client110NoblesseMemberKey[10][];
            for (int t = 0; t < 10; t++)
            {
                teams[t] =
                [
                    Client110NoblesseMemberKey.Empty,
                    Client110NoblesseMemberKey.Empty,
                    Client110NoblesseMemberKey.Empty,
                    Client110NoblesseMemberKey.Empty
                ];
            }
            return teams;
        }

        public void EnsureDefaultTeam(uint characterId)
        {
            int characNo = checked((int)characterId);
            for (int t = 0; t < 10; t++)
            {
                for (int s = 0; s < 4; s++)
                {
                    if (Teams[t][s].IsValid && Teams[t][s].CharacNo == characNo)
                        return;
                }
            }
            SelectedTeamIndex = 0;
            Teams[0][0] = new Client110NoblesseMemberKey(DefaultServerId, 0u, characNo);
        }

        public void InitializeRoomMembers(uint characterId)
        {
            EnsureDefaultTeam(characterId);
            int slotIdx = SelectedTeamIndex is >= 0 and < 10 ? SelectedTeamIndex : 0;
            var team = Teams[slotIdx];
            bool anyValid = false;
            for (int i = 0; i < 4; i++)
            {
                if (team[i].IsValid)
                {
                    Members[i] = new Client110NoblesseRoomMember(
                        team[i].ServerId,
                        team[i].MId,
                        team[i].CharacNo,
                        Client110NoblesseCodePackets.FullHpMpRate,
                        Client110NoblesseCodePackets.FullHpMpRate,
                        IsDeadOrDisabled: 0);
                    anyValid = true;
                }
                else
                {
                    Members[i] = Client110NoblesseRoomMember.Empty;
                }
            }

            if (!anyValid)
            {
                Members[0] = new Client110NoblesseRoomMember(
                    DefaultServerId, 0u, checked((int)characterId),
                    Client110NoblesseCodePackets.FullHpMpRate,
                    Client110NoblesseCodePackets.FullHpMpRate,
                    IsDeadOrDisabled: 0);
            }
            Buffs.Clear();
        }

        public void GenerateBoard()
        {
            // Area 0: 起点 none (已访问、已清空)
            Areas[0] = new Client110NoblesseAreaInfo(0, 0, -1, 1, -1, 1, 0, 0, 0, 0);

            int[] phaseCursors = new int[4];
            for (int area = 1; area <= 45; area++)
            {
                if (area == 8)
                {
                    Areas[area] = MakeBattleArea(area, 1, 490021452);
                    continue;
                }
                if (area == 20)
                {
                    Areas[area] = MakeBattleArea(area, 1, 490021465);
                    continue;
                }
                if (area == 31)
                {
                    Areas[area] = MakeBattleArea(area, 1, 490021478);
                    continue;
                }
                if (area == 43)
                {
                    Areas[area] = MakeBattleArea(area, 1, 490021491);
                    continue;
                }

                int phase = area <= 9 ? 0 : area <= 21 ? 1 : area <= 32 ? 2 : 3;
                var pool = PhaseNodePools[phase];
                var (nodeType, contentIdx) = pool[phaseCursors[phase]++ % pool.Length];
                Areas[area] = nodeType == 4
                    ? new Client110NoblesseAreaInfo(area, 4, contentIdx, 0, -1, 0, 0, 0, 0, 0)
                    : MakeBattleArea(area, nodeType, contentIdx);
            }

            // Area 46: 固定事件（全队回复 40% HP，备战最终领主）
            Areas[46] = new Client110NoblesseAreaInfo(46, 4, 20, 0, -1, 0, 0, 0, 0, 0);
            // Area 47: 最终 Boss 破坏之王后 (490021504 -> 400001978)
            Areas[47] = MakeBattleArea(47, 1, 490021504);

            CurrentAreaIndex = 0;
            BoardInitialized = true;
            InDungeonCombat = false;
            PendingTownBoardRefresh = false;
            ActiveDungeonId = 0;
            LootItems.Clear();
            ResetRewardSlots();
        }

        private static Client110NoblesseAreaInfo MakeBattleArea(int area, int nodeType, int passiveObjId)
            => new(area, nodeType, passiveObjId, IsVisited: 0, SubParam: -1, IsCleared: 0,
                BossHpRate: Client110NoblesseCodePackets.FullHpMpRate,
                ExpandHp0: Client110NoblesseCodePackets.FullHpMpRate,
                ExpandHp1: Client110NoblesseCodePackets.FullHpMpRate,
                ExpandHp2: Client110NoblesseCodePackets.FullHpMpRate);

        public void ResetRewardSlots()
        {
            for (int i = 0; i < 4; i++)
                RewardSlots[i] = Client110NoblesseRewardSlot.Empty;
        }

        public void AppendLoot(uint itemId, uint count)
        {
            if (LootItems.Count >= 12)
                return;
            byte[] core188 = Client110BakalRaidPackets.BuildDefaultBiddingItemCore188(itemId, count);
            LootItems.Add((itemId, count, core188));
        }

        public void PrepareFinalRewardSlots(string seedKey, Client110LegionEquipmentRewardPool? equipmentPool = null)
        {
            int totalSlots = 0;
            for (int i = 0; i < 4; i++)
            {
                var m = Members[i];
                if (m.ServerId != 0 && m.CharacNo >= 0)
                {
                    // 严格对齐 PVF noblessecode.etc [reward slot]：
                    // 主角色 100% 得 2 槽（消耗强化入场券额外 +1 = 3 槽）；副角色 90% 得 1 槽 / 10% 得 2 槽。
                    int slotCount = i == 0
                        ? (UsedEnhancedTicket ? 3 : 2)
                        : (DeterministicDraw($"{seedKey}:slot:{i}", i, 100u) < 10u ? 2 : 1);
                    RewardSlots[i] = new Client110NoblesseRewardSlot(m.ServerId, m.MId, m.CharacNo, slotCount);
                    totalSlots += slotCount;
                }
                else
                {
                    RewardSlots[i] = Client110NoblesseRewardSlot.Empty;
                }
            }

            // 强化入场券通关时额外保底追加 1 件高词条自定义/专属 105 史诗
            if (UsedEnhancedTicket && LootItems.Count < 12)
            {
                uint enhancedEpic = RollNoblesseBoardEpicItemId(
                    Difficulty, FinalBossDungeonId, $"{seedKey}:enhanced", preferCustom: true, equipmentPool);
                AppendLoot(enhancedEpic, 1u);
            }

            // 战利品展示池保底填满至少 totalSlots + 2 件真实 PVF 105 史诗（上限 12 件）
            int minPoolCount = Math.Min(12, Math.Max(4, totalSlots + 2));
            int padIdx = 0;
            while (LootItems.Count < minPoolCount)
            {
                uint epicId = RollNoblesseBoardEpicItemId(
                    Difficulty, FinalBossDungeonId, $"{seedKey}:pad:{padIdx++}", preferCustom: false, equipmentPool);
                AppendLoot(epicId, 1u);
            }
        }

        public byte[] BuildN2184()
            => Client110NoblesseCodePackets.N2184UserData(
                SelectedTeamIndex,
                Teams,
                RewardSlots,
                LootItems.Select(static x => x.Wire188).ToArray());

        public byte[] BuildN2185()
            => Client110NoblesseCodePackets.N2185RoomInfo(RoomState, Difficulty, StateTimestamp);

        public byte[] BuildN2186All()
            => Client110NoblesseCodePackets.N2186RoomAreaInfo(CurrentAreaIndex, Areas);

        public byte[] BuildN2187()
            => Client110NoblesseCodePackets.N2187RoomMembersInfo(Members, Buffs);
    }

    private sealed class RuntimeState(
        Func<DateTimeOffset> clock,
        ILocalItemTemplates? itemTemplates,
        Action<IReadOnlyList<uint>>? prepareItems,
        Client110LegionEquipmentRewardPool? equipmentPool,
        IClient110AdvancedDungeonStore? advancedStore)
    {
        public Client110ClearRewardCatalog? ClearRewards { get; init; }
        public readonly ConcurrentDictionary<uint, BoardSessionState> Characters = new();
        public readonly object PrepareLock = new();
        public Func<DateTimeOffset> Clock { get; } = clock;
        public ILocalItemTemplates? ItemTemplates { get; } = itemTemplates;
        public Action<IReadOnlyList<uint>>? PrepareItems { get; } = prepareItems;
        public Client110LegionEquipmentRewardPool? EquipmentPool { get; } = equipmentPool;
        public IClient110AdvancedDungeonStore? AdvancedStore { get; } = advancedStore;

        public BoardSessionState GetOrCreate(uint characterId)
            => Characters.GetOrAdd(characterId, static _ => new BoardSessionState());

        public int NowUnix() => checked((int)Math.Max(0, Clock().ToUnixTimeSeconds()));
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner,
        Func<DateTimeOffset>? clock = null,
        ILocalItemTemplates? itemTemplates = null,
        Action<IReadOnlyList<uint>>? prepareItems = null,
        Client110LegionEquipmentRewardPool? equipmentPool = null,
        IClient110AdvancedDungeonStore? advancedStore = null,
        Client110ClearRewardCatalog? clearRewards = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var runtime = new RuntimeState(clock ?? (() => DateTimeOffset.UtcNow), itemTemplates, prepareItems, equipmentPool, advancedStore) { ClearRewards = clearRewards };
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
                    yield return new(route.Key, new WrappedHandler(route.Value, runtime));
                    continue;
                }
            }
            yield return route;
        }

        // Serialize board edits, abandon and reward division for the same selection.
        var handler = LocalSessionProjectionGate.Serialize(new OwnedHandler(runtime));
        foreach (ushort op in OwnedOpcodes)
            yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op), handler);
    }

    public static bool IsNoblesseBoardDungeon(uint dungeonId)
        => dungeonId is >= 400001974u and <= 400002065u;

    private static LocalCharacter? ResolveCharacter(RouteContext context)
        => context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;

    private static int ResolveSpecialChannelId(RouteContext context)
        => context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby } ch
            ? ch.SpecialChannelId
            : 0;

    private static ValueTask SendReplyAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static bool IsInWaitingArea(RouteContext context)
        => context.Session.Snapshot.Get<LocalChannelState>()?.Position is { Town: TownId, Area: WaitingArea };

    private static ValueTask SendSquadSoloInfoAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        CancellationToken token)
        => SendNoticeAsync(
            context,
            Client110NoblesseCodePackets.SquadCharacterInfoNoticeOpcode,
            sequence,
            Client110NoblesseCodePackets.N1382SquadSoloInfo(checked((ushort)character.Id)),
            token);

    private static async ValueTask TeleportTownAreaAsync(
        RouteContext context,
        ushort sequence,
        ushort targetArea,
        CancellationToken token)
    {
        ushort targetX = targetArea == WaitingArea ? WaitingX : LobbyX;
        ushort targetY = targetArea == WaitingArea ? WaitingY : LobbyY;

        try
        {
            await context.Session.SubmitAsync(
                new LocalSpecialLobbyTeleportCommand(TownId, targetArea, targetX, targetY, 0),
                token);
        }
        catch (NotSupportedException)
        {
            // 最小化协议单测未注册 LocalEntryExecutor 时安全跳过状态更新。
        }

        if (ResolveCharacter(context) is { } character)
        {
            var movedView = LocalEntryModule.View(character) with
            {
                Town = (byte)TownId,
                Area = checked((byte)targetArea),
                X = targetX,
                Y = targetY,
                Direction = 0,
                AreaState = 0
            };
            await SendNoticeAsync(context, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(movedView), token);
            await SendNoticeAsync(context, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(movedView), token);
        }
    }

    private static async ValueTask<LocalDungeonOutcome?> TryPrepareBoardDungeonAsync(
        RouteContext context,
        uint targetDungeon,
        byte difficulty,
        CancellationToken token)
    {
        var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
        if (currentRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
            return null;

        try
        {
            var selectResult = await context.Session.SubmitAsync(new LocalDungeonSelectCommand(targetDungeon), token);
            if (selectResult.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged })
                return null;

            var enterResult = await context.Session.SubmitAsync(
                new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = difficulty },
                token);
            return enterResult.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } enterOutcome
                ? enterOutcome
                : null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static async ValueTask SendPreparedBoardDungeonEntryAsync(
        LocalDungeonOutcome enterOutcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
        await SendNoticeAsync(ctx110, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
        await Client110DungeonModule.SendEntryCoreAsync(enterOutcome, ctx110, sequence, acknowledgeEntry: false, token);
    }

    private sealed class OwnedHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var character = ResolveCharacter(context);
            if (character is null)
            {
                if (packet.Opcode != Client110NoblesseCodePackets.SyncExpandOpcode)
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(3), token);
                return new("Client110NoblesseRejected", "No selected character");
            }

            var state = runtime.GetOrCreate(character.Id);
            var owner = CaptureBoardOwner(context, character.Id);
            await HydrateNoblesseStateAsync(context, character.Id, state, runtime, token);
            if (runtime.AdvancedStore is not null && (owner is null || state.HydratedOwner != owner
                || owner != CaptureBoardOwner(context, character.Id)))
            {
                if (packet.Opcode != Client110NoblesseCodePackets.SyncExpandOpcode)
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                return new("Client110NoblesseRejected", "Board selection unavailable");
            }
            int now = runtime.NowUnix();

            switch (packet.Opcode)
            {
                case Client110NoblesseCodePackets.SetTeamOpcode: // C1992
                {
                    var req = Client110NoblesseCodePackets.ReadC1992(packet.Body);
                    if (req.TeamSlotIndex is < 0 or >= 10)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(4), token);
                        return new("Client110NoblesseRejected", "Invalid team slot");
                    }
                    var setTeamAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    if (setTeamAccount is not null && !setTeamAccount.Characters.IsDefaultOrEmpty)
                    {
                        foreach (var m in req.Members)
                        {
                            if (m.IsValid && !setTeamAccount.Characters.Any(c => c.Id == m.CharacNo))
                            {
                                await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(4), token);
                                return new("Client110NoblesseRejected", $"Member {m.CharacNo} does not belong to current account");
                            }
                        }
                    }
                    byte[] n2184;
                    lock (state.SyncRoot)
                    {
                        for (int i = 0; i < 4; i++)
                            state.Teams[req.TeamSlotIndex][i] = i < req.Members.Length ? req.Members[i] : Client110NoblesseMemberKey.Empty;
                        state.SelectedTeamIndex = req.TeamSlotIndex;
                        n2184 = state.BuildN2184();
                    }
                    await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    return new("Client110NoblesseTeamSaved", $"slot={req.TeamSlotIndex}");
                }

                case Client110NoblesseCodePackets.UpdateCharacsOpcode: // C1993
                {
                    var req = Client110NoblesseCodePackets.ReadC1993(packet.Body);
                    var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    byte[] n2184, n2187;
                    bool inCombat;
                    lock (state.SyncRoot)
                    {
                        inCombat = state.InDungeonCombat;
                        if (!inCombat && state.RoomState == 4)
                        {
                            int slotIdx = state.SelectedTeamIndex is >= 0 and < 10 ? state.SelectedTeamIndex : 0;
                            bool anyValid = false;
                            for (int i = 0; i < 4; i++)
                            {
                                var incoming = i < req.Members.Length ? req.Members[i] : Client110NoblesseMemberKey.Empty;
                                if (incoming.IsValid)
                                {
                                    // 若当前账号快照含角色列表且仅有一个角色不匹配时，仍保留同账号合法角色并确保 serverId 归位
                                    bool validOnAccount = account is null || account.Characters.IsDefaultOrEmpty
                                        || account.Characters.Any(c => c.Id == incoming.CharacNo);
                                    if (validOnAccount)
                                    {
                                        state.Teams[slotIdx][i] = incoming with
                                        {
                                            ServerId = incoming.ServerId == 0 ? DefaultServerId : incoming.ServerId
                                        };
                                        anyValid = true;
                                        continue;
                                    }
                                }
                                state.Teams[slotIdx][i] = Client110NoblesseMemberKey.Empty;
                            }
                            if (!anyValid)
                                state.Teams[slotIdx][0] = new Client110NoblesseMemberKey(DefaultServerId, 0u, checked((int)character.Id));
                            state.InitializeRoomMembers(character.Id);
                        }
                        n2184 = state.BuildN2184();
                        n2187 = state.BuildN2187();
                    }
                    await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    if (!inCombat)
                    {
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187, token);
                    }
                    return new("Client110NoblesseCharacsUpdated", "Team snapshots synchronized");
                }

                case Client110NoblesseCodePackets.CreateRoomOpcode: // C1994
                {
                    int diff = Math.Clamp(Client110NoblesseCodePackets.ReadC1994Difficulty(packet.Body), 0, 2);
                    byte[]? n2184 = null, n2185 = null, n2187 = null;
                    bool busy = false;
                    lock (state.SyncRoot)
                    {
                        if (state.InDungeonCombat
                            || (state.BoardInitialized && state.RoomState is 1 or 2 or 3)
                            || (state.LastRunSucceeded && state.LootItems.Count > 0))
                        {
                            busy = true;
                        }
                        else
                        {
                            state.Difficulty = diff;
                            state.RoomState = 4;
                            state.StateTimestamp = 0;
                            state.BoardInitialized = false;
                            state.InDungeonCombat = false;
                            state.PendingTownBoardRefresh = false;
                            state.ActiveDungeonId = 0;
                            state.LastRunSucceeded = false;
                            state.UsedEnhancedTicket = false;
                            state.LootItems.Clear();
                            state.ResetRewardSlots();
                            state.InitializeRoomMembers(character.Id);
                            n2184 = state.BuildN2184();
                            n2185 = state.BuildN2185();
                            n2187 = state.BuildN2187();
                        }
                    }
                    if (busy)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", "Board already active");
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184!, token);
                    await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187!, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185!, token);
                    await TeleportTownAreaAsync(context, packet.Sequence, targetArea: WaitingArea, token);
                    return new("Client110NoblesseRoomCreated", $"diff={diff}");
                }

                case Client110NoblesseCodePackets.ChangeDifficultyOpcode: // C1995
                {
                    int diff = Math.Clamp(Client110NoblesseCodePackets.ReadC1995Difficulty(packet.Body), 0, 2);
                    byte[]? n2185 = null;
                    bool invalidState = false;
                    lock (state.SyncRoot)
                    {
                        if (state.RoomState != 4)
                        {
                            invalidState = true;
                        }
                        else
                        {
                            state.Difficulty = diff;
                            n2185 = state.BuildN2185();
                        }
                    }
                    if (invalidState)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", "Cannot change difficulty after start");
                    }
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185!, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    return new("Client110NoblesseDifficultyChanged", $"diff={diff}");
                }

                case Client110NoblesseCodePackets.StartOpcode: // C1996
                {
                    bool alreadyStarted;
                    int selectedDiff;
                    lock (state.SyncRoot)
                    {
                        alreadyStarted = state.LastRunSucceeded || state.BoardInitialized && state.RoomState is 0 or 1 or 2 or 3;
                        selectedDiff = state.Difficulty;
                    }
                    if (alreadyStarted)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", "Board already started");
                    }

                    // 1) 名望预检（按 PVF antievilinfo.etc [channel kind] 80: 普通 16880 / 冒险 23788 / 勇士 27483）
                    var noblesseAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    var noblesseAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    if (noblesseAccount is not null && noblesseAssets is not null)
                    {
                        uint requiredFame = ResolveNoblesseRequiredFame(selectedDiff);
                        uint currentFame = LocalActorProjection.ResolveClient110Fame(noblesseAccount, character, noblesseAssets);
                        if (currentFame < requiredFame)
                        {
                            await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(4), token);
                            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                                LocalServerNoticePackets.Announcement($"{character.Name} 的冒险家名望不足（需要 {requiredFame:N0}），无法开启贵族机要。"), token);
                            return new("Client110NoblesseStartRejected", $"Fame below {requiredFame}");
                        }
                    }

                    // 2) 每周入场次数校验（上限 2 次，周四 06:00 重置，MySQL 落库）
                    long currentWeek = Client110AdvancedDungeonWeeklyRules.CurrentWeek(runtime.Clock());
                    if (runtime.AdvancedStore is { } advStore && !string.IsNullOrWhiteSpace(noblesseAccount?.Account))
                    {
                        var weekly = await advStore.ReadWeeklyAsync(noblesseAccount.Account, token);
                        if (!Client110AdvancedDungeonWeeklyRules.HasEntryRemaining(weekly, currentWeek, character.Id, FinalBossDungeonId))
                        {
                            await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(4), token);
                            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                                LocalServerNoticePackets.Announcement($"{character.Name} 本周的贵族机要入场次数已用尽。"), token);
                            return new("Client110NoblesseStartRejected", "Weekly quota exhausted");
                        }
                    }

                    var noblesseTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.NoblesseCode, selectedDiff);
                    var runId = Guid.NewGuid();
                    var noblesseCharge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
                        [new(context, noblesseAccount?.Account ?? "", character.Id, character.Name, packet.Sequence, owner)],
                        deliveryKeyPrefix: $"adv:noblesse:{runId:N}",
                        contentName: "贵族机要",
                        fatigueCost: 60,
                        requiredTickets: default,
                        optionalTickets: noblesseTickets.OptionalTickets,
                        freeFatigueTickets: noblesseTickets.FreeFatigueTickets,
                        missingTicketAnnouncementSuffix: null,
                        now: DateTimeOffset.FromUnixTimeSeconds(now),
                        token: token,
                        priorityTickets: noblesseTickets.EnhancedTickets);
                    if (!noblesseCharge.Success)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                            Client110NoblesseCodePackets.AckFailure(4), token);
                        if (!string.IsNullOrWhiteSpace(noblesseCharge.FailureAnnouncement))
                        {
                            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                                LocalServerNoticePackets.Announcement(noblesseCharge.FailureAnnouncement), token);
                        }
                        return new("Client110NoblesseStartRejected", "Entry fatigue/ticket unavailable");
                    }

                    bool usedEnhanced = noblesseCharge.ChargedTickets.Any(t =>
                        Client110EndgameEntryCostHelper.IsEnhancedNoblesseTicket(t.ConsumedTicketId));

                    byte[] n2187, n2186, n2185;
                    lock (state.SyncRoot)
                    {
                        state.InitializeRoomMembers(character.Id);
                        state.GenerateBoard();
                        state.UsedEnhancedTicket = usedEnhanced;
                        state.RewardRunId = runId;
                        state.RunCounter++;
                        state.RoomState = 1; // 直接进入 PLAYING 展开棋盘 HUD，避免客户端未触发 C2003 导致卡死在开场动画
                        state.StateTimestamp = now;
                        n2187 = state.BuildN2187();
                        n2186 = state.BuildN2186All();
                        n2185 = state.BuildN2185();
                    }
                    if (runtime.AdvancedStore is { } entryStore && !string.IsNullOrWhiteSpace(noblesseAccount?.Account))
                    {
                        try
                        {
                            await entryStore.MutateWeeklyAsync(
                                noblesseAccount.Account,
                                prev => Client110AdvancedDungeonWeeklyRules.RecordEntry(prev, currentWeek, character.Id, FinalBossDungeonId),
                                token);
                            await Client110DungeonModule.ProjectSpecialRewards110Async(
                                context, packet.Sequence, token, advancedStoreOverride: entryStore, nowOverride: runtime.Clock());
                        }
                        catch
                        {
                            // 扣减异常不阻断已扣费开局
                        }
                    }
                    await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                    // 实证 (0x15d5120 / 0x15d79bd / 0x15da1e0)：
                    // 1) 棋盘全程必须留在 Town 141 Area 2 (等待区)，绝不能错切 Area 3..50；
                    // 2) 须先发 N1382 创建 ActiveSquadMap[0]，再按 N2187 -> N2186(加载覆层图) -> N2185(state=1, 展开0x972/0x973) -> 补发 N2186(刷新0x973节点高亮) 下发。
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    if (!IsInWaitingArea(context))
                        await TeleportTownAreaAsync(context, packet.Sequence, targetArea: WaitingArea, token);
                    await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186, token);
                    return new("Client110NoblesseStarted", $"Board initialized (48 areas, enhanced={usedEnhanced})");
                }

                case Client110NoblesseCodePackets.RejoinOpcode: // C1997
                {
                    byte[]? n2184 = null, n2187 = null, n2186 = null, n2185 = null, n2189 = null;
                    int areaIdx = 0;
                    int roomState = 4;
                    bool canRejoin = false;
                    lock (state.SyncRoot)
                    {
                        if ((state.BoardInitialized && state.RoomState is 0 or 1 or 2 or 3)
                            || (state.LastRunSucceeded && state.LootItems.Count > 0))
                        {
                            canRejoin = true;
                            // 断线重连必须复位战斗锁定标志，防止副本中掉线后永久 err=7 卡死
                            state.InDungeonCombat = false;
                            state.ActiveDungeonId = 0;
                            state.PendingTownBoardRefresh = false;
                            areaIdx = state.CurrentAreaIndex;
                            roomState = state.RoomState;
                            n2184 = state.BuildN2184();
                            n2187 = state.BuildN2187();
                            n2186 = state.BuildN2186All();
                            n2185 = state.BuildN2185();
                            if (roomState == 2)
                                n2189 = Client110NoblesseCodePackets.N2189ResultData(state.LastRunSucceeded);
                        }
                    }
                    if (!canRejoin)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", "No active board session to rejoin");
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    if (!IsInWaitingArea(context))
                        await TeleportTownAreaAsync(context, packet.Sequence, targetArea: WaitingArea, token);
                    await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184!, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187!, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186!, token);
                    if (n2189 is not null)
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.ResultDataNoticeOpcode, packet.Sequence, n2189, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185!, token);
                    if (roomState == 1)
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186!, token);
                    return new("Client110NoblesseRejoined", $"area={areaIdx}");
                }

                case Client110NoblesseCodePackets.MoveAreaOpcode: // C1998
                {
                    int targetIdx = Client110NoblesseCodePackets.ReadC1998TargetArea(packet.Body);
                    byte[]? n2187 = null, n2186 = null;
                    ushort failCode = 0;
                    string? failReason = null;
                    lock (state.SyncRoot)
                    {
                        if (!state.BoardInitialized || state.RoomState != 1 || state.InDungeonCombat || targetIdx is < 0 or >= 48)
                        {
                            failCode = 7;
                            failReason = !state.BoardInitialized
                                ? "Board not initialized"
                                : state.RoomState != 1
                                    ? $"Invalid roomState {state.RoomState}"
                                    : state.InDungeonCombat
                                        ? "Cannot move while in dungeon combat"
                                        : $"Invalid move target {targetIdx}";
                        }
                        else if (!BoardAdjacency[state.CurrentAreaIndex].Contains(targetIdx))
                        {
                            failCode = 22;
                            failReason = $"Area {targetIdx} is not adjacent to {state.CurrentAreaIndex}";
                        }
                        else if (state.Areas[state.CurrentAreaIndex].IsCleared == 0
                            && state.Areas[targetIdx].IsCleared == 0
                            && state.Areas[targetIdx].IsVisited == 0)
                        {
                            // 防 0 战斗直跳 Boss：当前格未清空时，只允许回退到已访问/已清空的岔路格，禁止向未探索前格推进
                            failCode = 22;
                            failReason = $"Current area {state.CurrentAreaIndex} must be cleared before advancing to {targetIdx}";
                        }
                        else
                        {
                            state.CurrentAreaIndex = targetIdx;
                            state.Areas[targetIdx] = state.Areas[targetIdx] with { IsVisited = 1 };

                            // 移动恢复：存活成员 HP +3%, MP +5%
                            for (int i = 0; i < 4; i++)
                            {
                                if (state.Members[i].ServerId != 0 && state.Members[i].CharacNo >= 0 && state.Members[i].IsDeadOrDisabled == 0)
                                {
                                    state.Members[i] = state.Members[i] with
                                    {
                                        HpRate = Math.Min(Client110NoblesseCodePackets.FullHpMpRate, state.Members[i].HpRate + MoveHpRecovery),
                                        MpRate = Math.Min(Client110NoblesseCodePackets.FullHpMpRate, state.Members[i].MpRate + MoveMpRecovery)
                                    };
                                }
                            }
                            n2187 = state.BuildN2187();
                            n2186 = state.BuildN2186All();
                        }
                    }

                    if (failCode != 0)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(failCode), token);
                        return new("Client110NoblesseRejected", failReason ?? "Move rejected");
                    }
                    await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);

                    // 实证：棋盘移动全程保持在 Town 141 Area 2，由客户端 N2186 自动切换覆层地图并刷新 0x973 节点。
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187!, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186!, token);
                    return new("Client110NoblesseMoved", $"area={targetIdx}");
                }

                case Client110NoblesseCodePackets.SearchOpcode: // C1999
                {
                    int memberIdx = Math.Clamp(Client110NoblesseCodePackets.ReadC1999MemberIndex(packet.Body), 0, 3);
                    int areaIdx, eventId;
                    lock (state.SyncRoot)
                    {
                        areaIdx = state.CurrentAreaIndex;
                        eventId = state.BoardInitialized && state.Areas[areaIdx].NodeType == 4
                            ? state.Areas[areaIdx].ContentIndex
                            : 0;
                        state.ActiveMemberIndex = memberIdx;
                    }
                    // 实证：ACK 1999 成功分支必带 12B {areaIndex, eventId, memberIndex}
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110NoblesseCodePackets.AckAction12Success(areaIdx, eventId, memberIdx), token);
                    return new("Client110NoblesseSearched", $"area={areaIdx},event={eventId},member={memberIdx}");
                }

                case Client110NoblesseCodePackets.BehaviorOpcode: // C2000
                {
                    int memberIdx = Math.Clamp(Client110NoblesseCodePackets.ReadC2000MemberIndex(packet.Body), 0, 3);
                    bool initialized;
                    bool inCombat = false;
                    int roomState = 4;
                    bool memberAlive = false;
                    byte isCleared = 0;
                    int areaIdx = 0;
                    int nodeType = 0;
                    int contentIdx = -1;
                    int diff = 0;
                    lock (state.SyncRoot)
                    {
                        initialized = state.BoardInitialized;
                        if (initialized)
                        {
                            roomState = state.RoomState;
                            inCombat = state.InDungeonCombat;
                            areaIdx = state.CurrentAreaIndex;
                            nodeType = state.Areas[areaIdx].NodeType;
                            contentIdx = state.Areas[areaIdx].ContentIndex;
                            isCleared = state.Areas[areaIdx].IsCleared;
                            diff = state.Difficulty;
                            var chosenMember = state.Members[memberIdx];
                            memberAlive = chosenMember.ServerId != 0 && chosenMember.CharacNo >= 0 && chosenMember.IsDeadOrDisabled == 0;
                            if (memberAlive)
                                state.ActiveMemberIndex = memberIdx;
                        }
                    }

                    if (!initialized || roomState != 1 || inCombat || isCleared != 0 || nodeType == 0 || !memberAlive)
                    {
                        string rejectReason = !initialized
                            ? "Board not initialized"
                            : roomState != 1
                                ? $"Invalid roomState {roomState}"
                                : inCombat
                                    ? "Already in dungeon combat"
                                    : isCleared != 0
                                        ? $"Area {areaIdx} already cleared"
                                        : nodeType == 0
                                            ? "Start area has no behavior"
                                            : $"Member slot {memberIdx} is dead or empty";
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", rejectReason);
                    }

                    // 分支 A：事件格 (nodeType == 4)
                    if (nodeType == 4)
                    {
                        int targetMember = memberIdx;
                        int? teleportToArea = null;
                        int? decreaseCdSec = null;
                        byte[] n2187, n2186;
                        byte[]? n2184 = null;

                        lock (state.SyncRoot)
                        {
                            ApplyBoardEvent(state, areaIdx, contentIdx, memberIdx, character.Id, runtime.EquipmentPool,
                                ref targetMember, out teleportToArea, out decreaseCdSec, out bool lootAdded);
                            state.Areas[areaIdx] = state.Areas[areaIdx] with { IsCleared = 1 };
                            if (teleportToArea is int dest)
                            {
                                state.CurrentAreaIndex = dest;
                                state.Areas[dest] = state.Areas[dest] with { IsVisited = 1 };
                            }
                            n2187 = state.BuildN2187();
                            n2186 = state.BuildN2186All();
                            if (lootAdded)
                                n2184 = state.BuildN2184();
                        }

                        await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                            Client110NoblesseCodePackets.AckAction12Success(areaIdx, contentIdx, targetMember), token);
                        if (decreaseCdSec is int cd)
                            await SendNoticeAsync(context, Client110NoblesseCodePackets.DecreasedCoolTimeNoticeOpcode, packet.Sequence,
                                Client110NoblesseCodePackets.N2188DecreasedCoolTime(memberIdx, cd), token);
                        if (n2184 is not null)
                            await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186, token);
                        return new("Client110NoblesseEventResolved", $"area={areaIdx},event={contentIdx}");
                    }

                    // 分支 B：战斗格 (nodeType 1/2/3/5) -> 先原子提交进图事务，成功后再回 ACK 2000 + N27 + 进图包，防止失败黑屏卡死
                    if (!PassiveObjectToDungeon.TryGetValue(contentIdx, out uint targetDungeon))
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseRejected", $"Unknown battle passive object {contentIdx} at area {areaIdx}");
                    }

                    lock (state.SyncRoot)
                    {
                        state.InDungeonCombat = true;
                        state.ActiveDungeonId = targetDungeon;
                    }
                    var preparedEntry = await TryPrepareBoardDungeonAsync(context, targetDungeon, (byte)Math.Clamp(diff, 0, 2), token);
                    if (preparedEntry is null)
                    {
                        lock (state.SyncRoot)
                        {
                            state.InDungeonCombat = false;
                            state.ActiveDungeonId = 0;
                        }
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        return new("Client110NoblesseBattleRejected", $"area={areaIdx},dungeon={targetDungeon}");
                    }

                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110NoblesseCodePackets.AckAction12Success(areaIdx, -1, memberIdx), token);
                    await SendPreparedBoardDungeonEntryAsync(preparedEntry, context, packet.Sequence, token);
                    return new("Client110NoblesseBattleStarted", $"area={areaIdx},dungeon={targetDungeon},entered=True");
                }

                case Client110NoblesseCodePackets.SyncHpMpOpcode: // C2001
                {
                    var req = Client110NoblesseCodePackets.ReadC2001(packet.Body);
                    byte[]? wipeN2189 = null, wipeN2185 = null, wipeN2187 = null;
                    lock (state.SyncRoot)
                    {
                        int hp = Math.Clamp(req.HpRate, 0, Client110NoblesseCodePackets.FullHpMpRate);
                        int mp = Math.Clamp(req.MpRate, 0, Client110NoblesseCodePackets.FullHpMpRate);
                        if (req.SyncType == 0 && req.TargetId is >= 0 and < 4)
                        {
                            state.Members[req.TargetId] = state.Members[req.TargetId] with
                            {
                                HpRate = hp,
                                MpRate = mp,
                                IsDeadOrDisabled = hp == 0 ? (byte)1 : (byte)0
                            };
                            // 若全员阵亡且当前不在副本中，自动进入失败结算防止棋盘死锁
                            if (hp == 0 && state.BoardInitialized && state.RoomState == 1 && !state.InDungeonCombat && !state.AnyAliveMember())
                            {
                                state.LastRunSucceeded = false;
                                state.RoomState = 2;
                                state.StateTimestamp = now;
                                wipeN2189 = Client110NoblesseCodePackets.N2189ResultData(false);
                                wipeN2185 = state.BuildN2185();
                                wipeN2187 = state.BuildN2187();
                            }
                        }
                        else if (req.SyncType == 1 && req.TargetId is >= 0 and < 48 && state.BoardInitialized)
                        {
                            state.Areas[req.TargetId] = state.Areas[req.TargetId] with { BossHpRate = hp };
                        }
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    if (wipeN2189 is not null && wipeN2185 is not null && wipeN2187 is not null)
                    {
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, wipeN2187, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.ResultDataNoticeOpcode, packet.Sequence, wipeN2189, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, wipeN2185, token);
                    }
                    return new("Client110NoblesseHpMpSynced", $"type={req.SyncType},target={req.TargetId},hp={req.HpRate}");
                }

                case Client110NoblesseCodePackets.SyncExpandOpcode: // C2005 (无客户端 ACK handler)
                {
                    var req = Client110NoblesseCodePackets.ReadC2005(packet.Body);
                    lock (state.SyncRoot)
                    {
                        if (state.BoardInitialized && req.AreaIndex is >= 0 and < 48)
                        {
                            state.Areas[req.AreaIndex] = state.Areas[req.AreaIndex] with
                            {
                                ExpandHp0 = Math.Clamp(req.ExpandHp0, 0, Client110NoblesseCodePackets.FullHpMpRate),
                                ExpandHp1 = Math.Clamp(req.ExpandHp1, 0, Client110NoblesseCodePackets.FullHpMpRate),
                                ExpandHp2 = Math.Clamp(req.ExpandHp2, 0, Client110NoblesseCodePackets.FullHpMpRate)
                            };
                        }
                    }
                    return new("Client110NoblesseExpandSynced", $"area={req.AreaIndex}");
                }

                case Client110NoblesseCodePackets.GiveUpOpcode: // C2002
                {
                    byte[] n2184, n2189, n2185;
                    lock (state.SyncRoot)
                    {
                        state.LastRunSucceeded = false;
                        state.InDungeonCombat = false;
                        state.PendingTownBoardRefresh = false;
                        state.BoardInitialized = false;
                        state.ActiveDungeonId = 0;
                        state.UsedEnhancedTicket = false;
                        state.LootItems.Clear();
                        state.ResetRewardSlots();
                        state.Buffs.Clear();
                        state.RoomState = 4;
                        state.StateTimestamp = 0;
                        n2184 = state.BuildN2184();
                        n2189 = Client110NoblesseCodePackets.N2189ResultData(false);
                        n2185 = state.BuildN2185();
                    }
                    await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.ResultDataNoticeOpcode, packet.Sequence, n2189, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                    await TeleportTownAreaAsync(context, packet.Sequence, targetArea: 1, token);
                    return new("Client110NoblesseGivenUp", "Board run abandoned");
                }

                case Client110NoblesseCodePackets.MovieSkipOpcode: // C2003
                {
                    // DNF.exe 0x15dac00 & 0x15d5910 实证：
                    // - state=3 (0x15dac8f) 仅写入倒计时毫秒数，不会卸载海滩覆层也不会打开 0x212 战利品分配窗口；
                    // - state=4 (0x15dac61 -> 0x15d8c00(0) + 0x15d5690) 卸载海滩覆层并切回 Town 141 Area 2 等待区，
                    //   随后城镇加载回调 0x58c11aa -> 0x15d5910 校验 RoomState==4 && CanOpenRewardUI(0x15d5230) 自动弹出 0x212 分配界面！
                    byte[] n2185;
                    byte[]? n2184 = null;
                    bool reenterWaiting = false;
                    int nextRoomState;
                    lock (state.SyncRoot)
                    {
                        if (state.RoomState == 0)
                        {
                            state.RoomState = 1; // 开场动画 -> 棋盘进行
                        }
                        else if (state.RoomState == 2)
                        {
                            state.RoomState = 4; // 结算动画结束/跳过 -> 卸载海滩回等待区（胜利保留战利品自动弹 0x212）
                            state.StateTimestamp = 0;
                            state.BoardInitialized = false;
                            state.PendingTownBoardRefresh = false;
                            if (state.LastRunSucceeded)
                                n2184 = state.BuildN2184();
                            reenterWaiting = true;
                        }
                        nextRoomState = state.RoomState;
                        n2185 = state.BuildN2185();
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    if (n2184 is not null)
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                    if (reenterWaiting)
                        await TeleportTownAreaAsync(context, packet.Sequence, targetArea: WaitingArea, token);
                    return new("Client110NoblesseMovieSkipped", $"nextState={nextRoomState}");
                }

                case Client110NoblesseCodePackets.RewardMemberInventoryOpcode: // C2006
                {
                    var currentAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    string? accountName = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account;
                    var targetCharacNos = new List<int>(4);
                    lock (state.SyncRoot)
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            var slot = state.RewardSlots[i];
                            if (slot.RewardSlotCount <= 0)
                                continue;
                            targetCharacNos.Add(slot.CharacNo);
                        }
                        if (targetCharacNos.Count == 0)
                            targetCharacNos.Add(checked((int)character.Id));
                    }
                    var inventories = new List<Client110NoblesseMemberInventory>(targetCharacNos.Count);
                    foreach (int targetCharNo in targetCharacNos)
                    {
                        inventories.Add(await BuildMemberInventorySummaryAsync(
                            accountName, targetCharNo, character.Id, currentAssets, runtime, token));
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RewardMemberInventoryNoticeOpcode, packet.Sequence,
                        Client110NoblesseCodePackets.N2191RewardMemberInventory(inventories), token);
                    return new("Client110NoblesseRewardInventorySent", $"count={inventories.Count}");
                }

                case Client110NoblesseCodePackets.DivideRewardOpcode: // C2004
                {
                    var req = Client110NoblesseCodePackets.ReadC2004(packet.Body);
                    if (state.PendingVictorySave)
                        await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                    List<(int MemberIdx, int CharacNo, uint ItemId, uint Count)> chosenLoots = [];
                    Client110NoblessePersistedState board;
                    lock (state.SyncRoot)
                    {
                        board = ExportPersistedStateLocked(state, character.Id);

                        // 按成员槽位 (int32[4][3]) 严格解析与校验每人可领上限，防止越权与跨槽重复领取
                        var selectedIdx = new HashSet<int>();
                        for (int m = 0; m < 4; m++)
                        {
                            int maxForMember = state.RewardSlots[m].RewardSlotCount;
                            int targetCharNo = state.RewardSlots[m].CharacNo >= 0
                                ? state.RewardSlots[m].CharacNo
                                : checked((int)character.Id);
                            if (maxForMember <= 0)
                                continue;
                            int takenForMember = 0;
                            for (int s = 0; s < 3 && takenForMember < maxForMember; s++)
                            {
                                int flatIdx = m * 3 + s;
                                if (flatIdx >= req.Assignments12.Length)
                                    break;
                                int lootIdx = req.Assignments12[flatIdx];
                                if (lootIdx >= 0 && lootIdx < state.LootItems.Count && selectedIdx.Add(lootIdx))
                                {
                                    var loot = state.LootItems[lootIdx];
                                    chosenLoots.Add((m, targetCharNo, loot.ItemId, loot.Count));
                                    takenForMember++;
                                }
                            }
                        }

                        if (chosenLoots.Count == 0 && state.LootItems.Count > 0)
                        {
                            int fallbackTake = Math.Min(state.LootItems.Count, Math.Max(1, state.RewardSlots[0].RewardSlotCount));
                            for (int i = 0; i < fallbackTake; i++)
                            {
                                var loot = state.LootItems[i];
                                chosenLoots.Add((0, checked((int)character.Id), loot.ItemId, loot.Count));
                            }
                        }

                    }

                    if (!board.LastRunSucceeded)
                    {
                        bool alreadyConsumed = !board.BoardInitialized && board.LootItems.IsEmpty
                            && board.RewardDeliverySequence > 0;
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, alreadyConsumed
                            ? Client110NoblesseCodePackets.AckEmptySuccess()
                            : Client110NoblesseCodePackets.AckFailure(7), token);
                        return new(alreadyConsumed ? "Client110NoblesseRewardDivided" : "Client110NoblesseRejected",
                            "No completed board pending");
                    }
                    int deliverySeq = checked(board.RewardDeliverySequence + 1);
                    int clearDiff = Math.Clamp(board.Difficulty, 0, 2);

                    // 重试使用相同的角色、场次和发放序号，确保分配失败不会重抽。
                    string clearSeed = $"noblesse:clear:{character.Id}:{board.RunCounter}:{deliverySeq}";
                    int step = 0;
                    ImmutableArray<(uint ItemId, uint Count)> clearMaterials = runtime.ClearRewards is { } catalog
                            ? catalog.Draw(Client110ClearContent.Noblesse, clearDiff, character.Job,
                                character.Gameplay.Progression.GrowType, n => DeterministicDraw(clearSeed, step++, n))
                                .Select(i => (i.Id, (uint)i.Count)).ToImmutableArray()
                            : BuildNoblesseClearMaterials(clearDiff, clearSeed);

                    bool allDelivered = owner is not null && await TryDeliverLootMailByRecipientAsync(
                        context, owner, board, now, chosenLoots, clearMaterials, runtime, token);
                    if (!allDelivered)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckFailure(7), token);
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("战利品邮件发放失败，已为您保留全部战利品，请稍后重新点击分配。"), token);
                        return new("Client110NoblesseRewardDeliveryFailed", "Mail delivery failed; loot preserved");
                    }

                    byte[] n2184, n2185;
                    lock (state.SyncRoot)
                    {
                        if (state.RewardRunId != board.RewardRunId || state.RewardDeliverySequence != board.RewardDeliverySequence)
                            return new("Client110NoblesseRewardDivided", "Board changed after delivery");
                        state.RewardDeliverySequence = deliverySeq;
                        state.PendingVictorySave = false;
                        state.LootItems.Clear();
                        state.ResetRewardSlots();
                        state.RoomState = 4;
                        state.StateTimestamp = 0;
                        state.BoardInitialized = false;
                        state.InDungeonCombat = false;
                        state.PendingTownBoardRefresh = false;
                        state.ActiveDungeonId = 0;
                        state.LastRunSucceeded = false;
                        state.UsedEnhancedTicket = false;
                        n2184 = state.BuildN2184();
                        n2185 = state.BuildN2185();
                    }

                    if (owner != CaptureBoardOwner(context, character.Id))
                        return new("Client110NoblesseRewardDivided", "Selection changed after delivery");
                    if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } updated)
                        await Client110AssetsSkillsModule.ProjectMailbox110Async(context, packet.Sequence, updated, token);
                    if (runtime.AdvancedStore is { } rewardStore)
                    {
                        await Client110DungeonModule.ProjectSpecialRewards110Async(
                            context, packet.Sequence, token, advancedStoreOverride: rewardStore, nowOverride: runtime.Clock());
                    }

                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110NoblesseCodePackets.AckEmptySuccess(), token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                    await TeleportTownAreaAsync(context, packet.Sequence, targetArea: 1, token);
                    return new("Client110NoblesseRewardDivided", $"assigned={chosenLoots.Count},mats={clearMaterials.Length},mail={allDelivered}");
                }

                default:
                    throw new ProtocolException($"Unsupported Client110NoblesseCode opcode {packet.Opcode}");
            }
        }
    }

    private static bool HasDungeonTrulyExited(LocalDungeonState? afterRun, RouteResult innerResult)
    {
        if (innerResult.Outcome is "LocalDungeonSettlementChoicePreview"
            or "LocalDungeonSettlementExitConfirmed"
            or "LocalDungeonSettlementRejected"
            or "LocalRevivalRejected"
            or "LocalRevivalIgnored")
        {
            return false;
        }

        if (afterRun is null or { Phase: LocalDungeonPhase.Idle })
            return true;

        return innerResult.Outcome == "InnerOk";
    }

    private sealed class WrappedHandler(IFrameHandler inner, RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint beforeDungeonId = beforeRun?.Definition?.Id ?? 0u;
            bool wasCleared = beforeRun?.DungeonCleared == true;

            var result = await inner.HandleAsync(packet, context, token);

            var character = ResolveCharacter(context);
            if (character is null)
                return result;

            int channelId = ResolveSpecialChannelId(context);

            // 1. 进入 Channel 80 城镇初始化：推送 N2184 (预填单人 Team 0) + N2185，点亮 [mgr+0xad0]=1；
            //    若存在进行中的棋盘（断线重连进入大厅 Area 1），补发 N2190 (DISCONNECT_DATA) 点亮重连按钮，大厅内不误推 N2185(1) 避免 UI 错乱。
            // 注意：普通 C35(移动)/C36(换区) 绝不重发 N2185，仅在战斗退图后首个到达城镇的 C35 消费一次 PendingTownBoardRefresh。
            if (channelId == ChannelId && packet.Opcode is 4 or 120 or 143)
            {
                var state = runtime.GetOrCreate(character.Id);
                await HydrateNoblesseStateAsync(context, character.Id, state, runtime, token);
                bool inWaiting = IsInWaitingArea(context);
                byte[] n2184, n2185;
                byte[]? n2190 = null;
                lock (state.SyncRoot)
                {
                    state.EnsureDefaultTeam(character.Id);
                    n2184 = state.BuildN2184();
                    if (state.BoardInitialized && state.RoomState is 1 or 2 or 3)
                    {
                        n2190 = Client110NoblesseCodePackets.N2190DisconnectData(
                            state.SnapshotMemberKeys(), DefaultServerId, ChannelId);
                        n2185 = inWaiting
                            ? state.BuildN2185()
                            : Client110NoblesseCodePackets.N2185RoomInfo(4, state.Difficulty, 0);
                    }
                    else
                    {
                        n2185 = state.BuildN2185();
                    }
                }
                await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                if (n2190 is not null)
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.DisconnectDataNoticeOpcode, packet.Sequence, n2190, token);
                await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                return result;
            }

            // 1.5 贵族机要退图回城后的首条 C35（此时客户端 TownScene 已 100% 加载完毕、GetCurrentSceneType() == 1）：
            // 脱壳 DNF.exe 实证：
            // - C42/C72 退图响应到达时客户端仍处于 SCENE_DUNGEON(3)，N2186 (0x1415CE728) 会跳过 0x1415D4900（开门/删怪物桩/刷小地图）；
            // - N2185 (0x1415DAC34) 在 RoomState == newState 时直接短路忽略，导致未执行 0x1415D7430 OverlaySetup；
            // - 0x1415DAC40..0x1415DAC64 中 state=5 仅写 [rcx+0x438]=5 后静默返回（零动画零副作用），
            //   因此先发 N2185(5) 再发 N2185(1/2) 可强制触发 OverlaySetup，随后 N2186 在 SCENE_TOWN 解锁 3 扇传送门并清除旧怪物桩。
            if (channelId == ChannelId && packet.Opcode == 35
                && runtime.Characters.TryGetValue(character.Id, out var pendingState)
                && context.Session.Snapshot.Get<LocalDungeonState>() is null or { Phase: LocalDungeonPhase.Idle })
            {
                int refreshRoomState = 0;
                byte[]? rN2184 = null, rN2185Reset = null, rN2185 = null, rN2186 = null, rN2187 = null, rN2189 = null;
                lock (pendingState.SyncRoot)
                {
                    if (pendingState.PendingTownBoardRefresh && pendingState.BoardInitialized && !pendingState.InDungeonCombat)
                    {
                        pendingState.PendingTownBoardRefresh = false;
                        if (pendingState.RoomState is 1 or 2)
                        {
                            refreshRoomState = pendingState.RoomState;
                            rN2184 = pendingState.BuildN2184();
                            rN2185Reset = Client110NoblesseCodePackets.N2185RoomInfo(5, pendingState.Difficulty, pendingState.StateTimestamp);
                            rN2185 = pendingState.BuildN2185();
                            rN2186 = pendingState.BuildN2186All();
                            rN2187 = pendingState.BuildN2187();
                            if (refreshRoomState == 2)
                                rN2189 = Client110NoblesseCodePackets.N2189ResultData(pendingState.LastRunSucceeded);
                        }
                    }
                }

                if (refreshRoomState == 1 && rN2184 is not null && rN2185Reset is not null && rN2185 is not null && rN2186 is not null && rN2187 is not null)
                {
                    await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, rN2187, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, rN2186, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, rN2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, rN2185Reset, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, rN2185, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, rN2186, token);
                }
                else if (refreshRoomState == 2 && rN2184 is not null && rN2185Reset is not null && rN2185 is not null && rN2186 is not null && rN2187 is not null && rN2189 is not null)
                {
                    await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, rN2187, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, rN2186, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.ResultDataNoticeOpcode, packet.Sequence, rN2189, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, rN2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, rN2185Reset, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, rN2185, token);
                }
                return result;
            }

            // 2. 贵族机要棋盘战斗副本退图 (C42/C72)：严格放过 ChoicePreview；
            //    PVF 中 34 张棋盘副本带 [direct eplp on clear dungeon]，通关后客户端可能走 C42 或 C72 回城，
            //    只要 wasCleared && BoardInitialized 统一置 IsCleared=1 / 追加战利品 / 触发终局结算；未通关主动撤退则仅恢复棋盘。
            if (packet.Opcode is 42 or 72 && IsNoblesseBoardDungeon(beforeDungeonId))
            {
                var afterExitRun = context.Session.Snapshot.Get<LocalDungeonState>();
                if (!HasDungeonTrulyExited(afterExitRun, result))
                    return result;

                var state = runtime.GetOrCreate(character.Id);
                int now = runtime.NowUnix();
                int roomState;
                byte[] n2184, n2185, n2186, n2187;
                byte[]? n2189 = null;

                lock (state.SyncRoot)
                {
                    state.InDungeonCombat = false;
                    state.ActiveDungeonId = 0;
                    int areaIdx = Math.Clamp(state.CurrentAreaIndex, 0, 47);

                    if (wasCleared && state.BoardInitialized)
                    {
                        state.Areas[areaIdx] = state.Areas[areaIdx] with
                        {
                            IsCleared = 1,
                            BossHpRate = 0,
                            ExpandHp0 = 0,
                            ExpandHp1 = 0,
                            ExpandHp2 = 0
                        };
                        string cellSeed = $"noblesse:cell:{character.Id}:{state.RunCounter}:{areaIdx}:{beforeDungeonId}";
                        bool isPhaseBossOrFinal = beforeDungeonId == FinalBossDungeonId || areaIdx is 8 or 20 or 31 or 43 or FinalBossAreaIndex;
                        uint epicId = RollNoblesseBoardEpicItemId(
                            state.Difficulty, beforeDungeonId, cellSeed,
                            preferCustom: isPhaseBossOrFinal && state.Difficulty >= 1,
                            equipmentPool: runtime.EquipmentPool);
                        state.AppendLoot(epicId, 1u);

                        if (beforeDungeonId == FinalBossDungeonId || areaIdx == FinalBossAreaIndex)
                        {
                            state.LastRunSucceeded = true;
                            state.PendingVictorySave = runtime.AdvancedStore is not null;
                            state.PrepareFinalRewardSlots($"noblesse:final:{character.Id}:{state.RunCounter}", runtime.EquipmentPool);
                            state.RoomState = 2; // 结算胜利动画 (随后 C2003 -> state=3 分配)
                            state.StateTimestamp = now;
                            n2189 = Client110NoblesseCodePackets.N2189ResultData(true);
                        }
                    }
                    else if (!wasCleared && state.BoardInitialized && state.RoomState == 1 && !state.AnyAliveMember())
                    {
                        // 全员阵亡退图：自动进入失败结算 (N2189(0) -> N2185(state=2))，避免死锁在棋盘
                        state.LastRunSucceeded = false;
                        state.RoomState = 2;
                        state.StateTimestamp = now;
                        n2189 = Client110NoblesseCodePackets.N2189ResultData(false);
                    }

                    roomState = state.RoomState;
                    if (state.BoardInitialized && roomState is 1 or 2)
                        state.PendingTownBoardRefresh = true;
                    n2184 = state.BuildN2184();
                    n2185 = state.BuildN2185();
                    n2186 = state.BuildN2186All();
                    n2187 = state.BuildN2187();
                }

                await PersistNoblesseStateAsync(context, character.Id, state, runtime, token);
                // 底层 ProjectRevivalAsync 已发送回到 Town 141 Area 2 的 N23+N24；仅在位置偏离或单测空桩时补发，避免重复双切图
                if (!IsInWaitingArea(context) || result.Outcome == "InnerOk")
                    await TeleportTownAreaAsync(context, packet.Sequence, targetArea: WaitingArea, token);
                await SendSquadSoloInfoAsync(context, packet.Sequence, character, token);
                await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomMembersInfoNoticeOpcode, packet.Sequence, n2187, token);
                await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186, token);
                if (n2189 is not null)
                {
                    // 实证硬序：N2189(1=胜利/0=全灭失败) 必须在 N2185(state=2) 之前发送！
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.ResultDataNoticeOpcode, packet.Sequence, n2189, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                }
                else
                {
                    await SendNoticeAsync(context, Client110NoblesseCodePackets.UserDataNoticeOpcode, packet.Sequence, n2184, token);
                    if (roomState == 1)
                    {
                        // 实证 (0x15db121 -> 0x15d7430 -> 0x15d5690)：同格通关或撤退回城必须下发 N2185(state=1) 重挂覆层并解锁角色移动，再补发 N2186 刷新 0x973 棋盘节点！
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomInfoNoticeOpcode, packet.Sequence, n2185, token);
                        await SendNoticeAsync(context, Client110NoblesseCodePackets.RoomAreaInfoNoticeOpcode, packet.Sequence, n2186, token);
                    }
                }
            }

            return result;
        }
    }

    private static void ApplyBoardEvent(
        BoardSessionState state,
        int areaIdx,
        int eventId,
        int memberIdx,
        uint characterId,
        Client110LegionEquipmentRewardPool? equipmentPool,
        ref int targetMember,
        out int? teleportToArea,
        out int? decreaseCdSec,
        out bool lootAdded)
    {
        teleportToArea = null;
        decreaseCdSec = null;
        lootAdded = false;

        switch (eventId)
        {
            case 0: // 全队回血 10%
            case 2: // 全队回血 20%
            case 20: // 全队回血 40%
            {
                int heal = eventId == 0 ? 100_000 : eventId == 2 ? 200_000 : 400_000;
                for (int i = 0; i < 4; i++)
                {
                    if (state.Members[i].IsDeadOrDisabled == 0)
                        state.Members[i] = state.Members[i] with
                        {
                            HpRate = Math.Min(Client110NoblesseCodePackets.FullHpMpRate, state.Members[i].HpRate + heal)
                        };
                }
                break;
            }
            case 8: // 复活 1 名阵亡成员
            {
                int revived = -1;
                for (int i = 0; i < 4; i++)
                {
                    if (state.Members[i].ServerId != 0 && state.Members[i].CharacNo >= 0 && state.Members[i].IsDeadOrDisabled != 0)
                    {
                        state.Members[i] = state.Members[i] with
                        {
                            HpRate = Client110NoblesseCodePackets.FullHpMpRate,
                            MpRate = Client110NoblesseCodePackets.FullHpMpRate,
                            IsDeadOrDisabled = 0
                        };
                        revived = i;
                        break;
                    }
                }
                targetMember = revived;
                break;
            }
            case 16: // 减少技能冷却 500s
                decreaseCdSec = 500;
                break;
            case 4:
                state.Buffs.Add(new Client110NoblesseBuffEntry(0, 12, -1));
                break;
            case 6:
                state.Buffs.Add(new Client110NoblesseBuffEntry(1, 15, -1));
                break;
            case 12:
                state.Buffs.Add(new Client110NoblesseBuffEntry(2, 15, -1));
                break;
            case 14:
                state.Buffs.Add(new Client110NoblesseBuffEntry(3, 50, -1));
                break;
            case 23:
                state.Buffs.Add(new Client110NoblesseBuffEntry(4, 20, -1));
                break;
            case 10: // 隐藏宝箱：产出真实 PVF 105 史诗装备（移除旧 100 级神话罐 10317336）
            {
                uint boxEpic = RollNoblesseBoardEpicItemId(
                    state.Difficulty, 0u, $"noblesse:event10:{characterId}:{state.RunCounter}:{areaIdx}",
                    preferCustom: state.Difficulty >= 1, equipmentPool: equipmentPool);
                state.AppendLoot(boxEpic, 1u);
                lootAdded = true;
                break;
            }
            case 18: // 向前推进传送
            {
                var next = BoardAdjacency[areaIdx].FirstOrDefault(static x => x >= 0);
                if (next > 0)
                    teleportToArea = next;
                break;
            }
            case 19: // 直接传送至最终 Boss 47
                teleportToArea = FinalBossAreaIndex;
                break;
            default:
                // 其余 Buff/NPC 汇合事件默认赋予一个通用增益
                if (eventId is >= 24 and <= 31)
                    state.Buffs.Add(new Client110NoblesseBuffEntry(eventId is >= 29 ? eventId - 24 : eventId - 16, 15, eventId >= 29 ? -1 : 3));
                break;
        }
    }
}
