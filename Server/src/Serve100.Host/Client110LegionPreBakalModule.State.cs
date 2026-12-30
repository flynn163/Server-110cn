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

public static partial class Client110LegionPreBakalModule
{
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
        IClient110DumplingHouseStore? dumplings = null,
        bool enforceWeeklyQuotas = false,
        IClient110AdvancedDungeonStore? weeklyStore = null)
    {
        public Client110ClearRewardCatalog? ClearRewards { get; init; }
        public LocalPartyDungeonCoordinator? PartyDungeons { get; init; }
        public IClient110DumplingHouseStore? Dumplings { get; } = dumplings;
        public Client110LegionBakalCatalog Catalog { get; } = catalog;
        public bool StrictGates { get; } = strictGates;
        public bool EnforceWeeklyQuotas { get; } = strictGates || enforceWeeklyQuotas;
        public IClient110AdvancedDungeonStore? WeeklyStore { get; } = weeklyStore;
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
        private readonly ConcurrentDictionary<(string Account, ushort CharacterId, long Week), byte> _weeklyHydrated = new();

        public async ValueTask HydrateWeeklyUsageAsync(
            string account, ushort characterId, CharacterContentState state, CancellationToken token)
        {
            if (WeeklyStore is null || string.IsNullOrWhiteSpace(account) || characterId == 0)
                return;
            long week = CurrentWeekKey();
            var hydrateKey = (account, characterId, week);
            if (_weeklyHydrated.ContainsKey(hydrateKey))
                return;
            try
            {
                var weekly = await WeeklyStore.ReadWeeklyAsync(account, token);
                var ispins = Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly, week, characterId, Client110AdvancedDungeonWeeklyRules.IspinsBucketDungeonId);
                var cloister = Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly, week, characterId, Client110AdvancedDungeonWeeklyRules.CloisterBucketDungeonId);
                var dusky = Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly, week, characterId, Client110AdvancedDungeonWeeklyRules.DuskyIslandBucketDungeonId);
                var preBakal = Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly, week, characterId, Client110AdvancedDungeonWeeklyRules.PreBakalBucketDungeonId);
                lock (state.SyncRoot)
                {
                    if (state.WeekKey == week)
                    {
                        if (ispins.EntryUsed > state.IspinsWeeklyEntryUsed)
                            state.IspinsWeeklyEntryUsed = ispins.EntryUsed;
                        if (ispins.RewardUsed > 0)
                            Array.Fill(state.IspinsPhaseRewardUsed, (ushort)1);
                        if (cloister.EntryUsed > state.CloisterWeeklyEntryUsed)
                            state.CloisterWeeklyEntryUsed = cloister.EntryUsed;
                        if (cloister.RewardUsed > 0)
                            Array.Fill(state.CloisterPhaseRewardUsed, (ushort)1);
                        if (dusky.EntryUsed > state.DuskyWeeklyEntryUsed)
                            state.DuskyWeeklyEntryUsed = dusky.EntryUsed;
                        if (dusky.RewardUsed > 0)
                            Array.Fill(state.DuskyPhaseRewardUsed, (ushort)1);
                        if (preBakal.EntryUsed > state.PreBakalWeeklyEntryUsed)
                            state.PreBakalWeeklyEntryUsed = preBakal.EntryUsed;
                        if (preBakal.RewardUsed > 0)
                            state.PreBakalWeeklyRewardClaimed = true;
                    }
                }
                _weeklyHydrated[hydrateKey] = 1;
            }
            catch
            {
                // 持久化恢复失败时不阻断当前帧流程
            }
        }

        public async ValueTask PersistWeeklyUsageAsync(
            string account, ushort characterId, uint bucketDungeonId, bool isRewardClear, CancellationToken token)
        {
            if (WeeklyStore is null || string.IsNullOrWhiteSpace(account) || characterId == 0)
                return;
            long week = CurrentWeekKey();
            try
            {
                await WeeklyStore.MutateWeeklyAsync(
                    account,
                    prev => isRewardClear
                        ? Client110AdvancedDungeonWeeklyRules.RecordClearReward(prev, week, characterId, bucketDungeonId)
                        : Client110AdvancedDungeonWeeklyRules.RecordEntry(prev, week, characterId, bucketDungeonId),
                    token);
            }
            catch
            {
                // 持久化写入失败时不阻断当前帧流程
            }
        }

        public (ushort Entries, byte RewardMask) ReadPartyProgress(LocalPartyIdentity identity, int channel)
        {
            if (!_states.TryGetValue(new(identity.Account, identity.Character), out var state))
                return default;
            long week = CurrentWeekKey();
            lock (state.SyncRoot)
            {
                // Reading a roster must not create a run or perform the weekly reset.
                if (state.WeekKey != week) return default;
                var (entries, rewards, status) = channel switch
                {
                    81 => (state.IspinsWeeklyEntryUsed, state.IspinsPhaseRewardUsed, state.IspinsState),
                    84 => (state.CloisterWeeklyEntryUsed, state.CloisterPhaseRewardUsed, state.CloisterState),
                    91 => (state.DuskyWeeklyEntryUsed, state.DuskyPhaseRewardUsed, state.DuskyState),
                    _ => throw new ArgumentOutOfRangeException(nameof(channel))
                };
                if (!EnforceWeeklyQuotas && status is LegionContentStateIdle or LegionContentStateFinished)
                    return (entries, 0);
                byte mask = 0;
                for (int i = 0; i < (channel == 81 ? 4 : 3); ++i)
                    if (rewards[i] != 0) mask |= (byte)(1 << i);
                return (entries, mask);
            }
        }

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
        public bool LegionStartInFlight { get; set; }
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
}
