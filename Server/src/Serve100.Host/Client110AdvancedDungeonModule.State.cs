using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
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
        public bool StartInFlight;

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
        byte LeaderSlot = 0)
    {
        public Guid AdmissionAttempt { get; init; }
        public LocalCommerceOwnerScope? AdmissionOwner { get; init; }
        public uint AdmissionDungeon { get; init; }
        public uint AdmissionFame { get; init; }
    }

    private sealed class RuntimeState(
        Func<DateTimeOffset> clock,
        ILocalItemTemplates? itemTemplates,
        Action<IEnumerable<uint>>? prepareItems,
        LocalPartyWorld? parties,
        Client110LegionEquipmentRewardPool? equipmentPool,
        LocalPartyDungeonCoordinator? partyDungeons,
        IClient110AdvancedDungeonStore? advancedStore,
        int startCountdownMs = 0,
        LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
    {
        public Client110ClearRewardCatalog? ClearRewards { get; init; }
        public LocalContentPhase ContentPhase { get; } = contentPhase;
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
}
