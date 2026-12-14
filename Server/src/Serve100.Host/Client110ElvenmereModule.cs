using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 艾尔文泪湖（Elvenmere, Town 38 Area 7, Gate 163, Dungeon 100003126）全链路闭环宿主模块：
/// 严格对齐 DNF.exe 0xeb5140/0xebe8a0/0xeb5750/0xebd3b0/0x3fc1da0/0xeb9280/0xeb9c10/0xebb960/0xebbcb0/0x3fc71ac/0x3fb7080 反汇编与 Script.pvf 实证：
/// 1) 城镇 38/7、C15 选图与进等候室 C37 后均下发 N2201(currentFloor=0)，绝不下发 0xFF（0xFF 会直接触发 0xebd553 切入结算 state=2）；
/// 2) 玩家走近等候室/本层传送门 109084535 发出 C2014(mode=0) 时，按严格顺序下发：
///    N2201(body[2]=targetFloor) -> N2202(清层奖励假人 109014526) -> ACK2014([1,0,0,0,0,0])；
/// 3) 玩家清完本层全部波次后，客户端自动刷出并处决 109014526 上报 C39：
///    服务端必须先下发 9B 空掉落 N38(deadActor=actorKey, dropCount=0) 驱动客户端 0x3fc71ac 销毁 109014526，
///    使下一帧 0xeb9c10 命中 0xebab2d -> 0xebadde 显形开启传送门 109084535；
///    同时按 elvenmere.cos 幂等发放并持久化每周奖励（1~100 层）与赛季奖励（5~100 层共 20 档），再回推更新后的 N2201；
/// 4) 第 100 层 109014526 被处决（或玩家在战斗层 C40 阵亡）后，下发 N2201(body[2]=0xFF) 驱动客户端切 state=2 并发 C2014(mode=1)；
/// 5) 收到 C2014(mode=1) 时下发 N2202(最终通关假人 109014527) + ACK2014：客户端回等候室弹 0x214 结算窗，
///    玩家关闭 0x214 后自动处决 109014527 上报 C39 -> 服务端下发 N38 + N31(0B)，开启右上角 EPLP「返回城镇」按钮完成 C72(1,2) 退图闭环。
/// </summary>
public static class Client110ElvenmereModule
{
    public const uint DungeonId = 100003126u;
    public const int GateId = 163;
    public const ushort TownId = 38;
    public const ushort AreaId = 7;

    // elvenmere.cos 官方假人怪物模板 ID
    public const uint FloorClearDummyMonsterId = 109014526u;
    public const uint DungeonClearDummyMonsterId = 109014527u;

    // elvenmere.cos 官方每周货币材料模板 ID
    public const uint LeafRewardItemId = 10336354u;   // 1~60 层：艾尔文树叶（低阶货币）
    public const uint SeedRewardItemId = 10332382u;   // 61~100 层：生命的种子（高阶货币）

    private const ushort MinDummyActorKey = 0x7001;
    private const ushort MaxDummyActorKey = 0x7EFF;

    private sealed class AccountProgress
    {
        public readonly object SyncRoot = new();
        public bool LoadedFromStore;
        public int WeekKey;
        public byte StartFloor;
        public byte PendingStartFloor;
        public byte WeeklyClearFloor;
        public byte CurrentFloor = Client110ElvenmerePackets.WaitingRoomFloor;
        public ushort PendingFloorDummyActorKey;
        public ushort PendingClearDummyActorKey;
        public ushort NextDummyActorKey = MinDummyActorKey;
        public readonly byte[] WeeklyRewards = new byte[100];
        public readonly byte[] SeasonRewards = new byte[100];
    }

    private sealed class RuntimeState(
        Func<DateTimeOffset> clock,
        ILocalItemTemplates? itemTemplates,
        Action<IEnumerable<uint>>? prepareItems,
        IClient110AdvancedDungeonStore? advancedStore)
    {
        public Func<DateTimeOffset> Clock { get; } = clock;
        public ILocalItemTemplates? ItemTemplates { get; } = itemTemplates;
        public Action<IEnumerable<uint>>? PrepareItems { get; } = prepareItems;
        public IClient110AdvancedDungeonStore? AdvancedStore { get; } = advancedStore;
        private readonly ConcurrentDictionary<string, AccountProgress> _byAccount = new(StringComparer.Ordinal);

        public async ValueTask<AccountProgress> GetOrLoadAsync(string accountKey, DateTimeOffset nowUtc, CancellationToken token)
        {
            int weekKey = ComputeResetWeekKey(nowUtc);
            var state = _byAccount.GetOrAdd(accountKey, _ => new AccountProgress { WeekKey = weekKey });

            bool needsLoad;
            lock (state.SyncRoot)
            {
                needsLoad = AdvancedStore is not null && !state.LoadedFromStore;
            }

            if (needsLoad && AdvancedStore is not null)
            {
                var persisted = (await AdvancedStore.ReadElvenmereAsync(accountKey, token)).NormalizeForWeek(weekKey);
                lock (state.SyncRoot)
                {
                    if (!state.LoadedFromStore)
                    {
                        ApplyPersistedLocked(state, persisted);
                        state.LoadedFromStore = true;
                    }
                }
            }

            bool weekReset = false;
            lock (state.SyncRoot)
            {
                if (state.WeekKey != weekKey)
                {
                    state.WeekKey = weekKey;
                    state.StartFloor = 0;
                    state.PendingStartFloor = 0;
                    state.WeeklyClearFloor = 0;
                    state.CurrentFloor = Client110ElvenmerePackets.WaitingRoomFloor;
                    state.PendingFloorDummyActorKey = 0;
                    state.PendingClearDummyActorKey = 0;
                    Array.Clear(state.WeeklyRewards, 0, state.WeeklyRewards.Length);
                    // SeasonRewards 跨周永久保留，绝不清空！
                    weekReset = true;
                }
            }

            if (weekReset)
                await PersistAsync(accountKey, state, token);

            return state;
        }

        public async ValueTask PersistAsync(string accountKey, AccountProgress state, CancellationToken token)
        {
            if (AdvancedStore is null)
                return;

            Client110ElvenmerePersistedState snapshot;
            lock (state.SyncRoot)
            {
                snapshot = new Client110ElvenmerePersistedState
                {
                    WeekKey = state.WeekKey,
                    StartFloor = state.StartFloor,
                    WeeklyClearFloor = state.WeeklyClearFloor,
                    WeeklyRewards = ImmutableArray.Create(state.WeeklyRewards),
                    SeasonRewards = ImmutableArray.Create(state.SeasonRewards)
                };
            }

            await AdvancedStore.MutateElvenmereAsync(accountKey, _ => snapshot, token);
        }

        private static void ApplyPersistedLocked(AccountProgress state, Client110ElvenmerePersistedState persisted)
        {
            state.WeekKey = persisted.WeekKey;
            state.StartFloor = persisted.StartFloor;
            state.WeeklyClearFloor = persisted.WeeklyClearFloor;
            Array.Clear(state.WeeklyRewards, 0, state.WeeklyRewards.Length);
            if (!persisted.WeeklyRewards.IsDefault && persisted.WeeklyRewards.Length > 0)
                persisted.WeeklyRewards.AsSpan(0, Math.Min(100, persisted.WeeklyRewards.Length)).CopyTo(state.WeeklyRewards);
            Array.Clear(state.SeasonRewards, 0, state.SeasonRewards.Length);
            if (!persisted.SeasonRewards.IsDefault && persisted.SeasonRewards.Length > 0)
                persisted.SeasonRewards.AsSpan(0, Math.Min(100, persisted.SeasonRewards.Length)).CopyTo(state.SeasonRewards);
        }
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> existing,
        Func<DateTimeOffset>? clock = null,
        ILocalItemTemplates? itemTemplates = null,
        Action<IEnumerable<uint>>? prepareItems = null,
        IClient110AdvancedDungeonStore? advancedStore = null,
        ILocalQuestCatalog? quests = null)
    {
        var runtime = new RuntimeState(clock ?? (() => DateTimeOffset.UtcNow), itemTemplates, prepareItems, advancedStore);
        bool hasTeleport = false;

        foreach (var route in existing)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            {
                if (route.Key.Opcode == Client110ElvenmerePackets.TeleportMapOpcode)
                {
                    hasTeleport = true;
                    yield return new(route.Key, LocalSessionProjectionGate.Serialize(new TeleportHandler(runtime)));
                    continue;
                }
                if (route.Key.Opcode is 15 or 34 or 36 or 37 or 39 or 40 or 46 or 117)
                {
                    yield return new(route.Key, new LifecycleWrapper(route.Value, runtime, quests));
                    continue;
                }
            }
            yield return route;
        }

        if (!hasTeleport)
        {
            yield return new(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110ElvenmerePackets.TeleportMapOpcode),
                LocalSessionProjectionGate.Serialize(new TeleportHandler(runtime)));
        }
    }

    public static (uint ItemId, uint Count) WeeklyRewardForFloor(byte floor)
    {
        if (floor is < 1 or > 100)
            return (0, 0);
        if (floor <= 34) return (LeafRewardItemId, 5);
        if (floor == 35) return (LeafRewardItemId, 30);
        if (floor <= 59) return (LeafRewardItemId, 7);
        if (floor == 60) return (LeafRewardItemId, 40);
        if (floor <= 84) return (SeedRewardItemId, 15);
        if (floor == 85) return (SeedRewardItemId, 100);
        if (floor <= 99) return (SeedRewardItemId, 20);
        return (SeedRewardItemId, 150);
    }

    /// <summary>
    /// elvenmere.cos [season reward] 全量 20 档赛季首通奖励（每 5 层一次，跨周永久限领一次）。
    /// </summary>
    public static (uint ItemId, uint Count) SeasonRewardForFloor(byte floor) => floor switch
    {
        5 => (10333027u, 1u),
        10 => (10333726u, 1u),
        15 => (10332755u, 1u),
        20 => (10332756u, 1u),
        25 => (10333719u, 5u),
        30 => (10333033u, 1u),
        35 => (10333023u, 1u),
        40 => (10332761u, 1u),
        45 => (10333034u, 1u),
        50 => (10333035u, 1u),
        55 => (10333036u, 1u),
        60 => (10332758u, 1u),
        65 => (10332764u, 1u),
        70 => (10332759u, 1u),
        75 => (10333037u, 1u),
        80 => (10333038u, 1u),
        85 => (10333039u, 1u),
        90 => (10333025u, 1u),
        95 => (10333026u, 1u),
        100 => (10333022u, 1u),
        _ => (0u, 0u)
    };

    internal static byte ResolveStartFloor(uint battleGroupType, ushort selectedStage)
    {
        if (selectedStage is >= 1 and <= 100)
            return (byte)selectedStage;
        if (battleGroupType <= 3)
        {
            return battleGroupType switch
            {
                1 => 36,
                2 => 61,
                3 => 86,
                _ => 1
            };
        }
        return 1;
    }

    internal static int ComputeResetWeekKey(DateTimeOffset nowUtc)
    {
        // DNF 国服周四 06:00 (UTC+8) = 周三 22:00 UTC
        var shifted = nowUtc.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int daysSinceThu = ((int)shifted.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        var thursday = shifted.Date.AddDays(-daysSinceThu);
        return thursday.Year * 10000 + thursday.Month * 100 + thursday.Day;
    }

    internal static async ValueTask ProjectTownQuestProgressAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        IClient110AdvancedDungeonStore? store,
        DateTimeOffset nowUtc,
        CancellationToken token)
    {
        if (quests is null || store is null)
            return;
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Account: var accountKey, Phase: LocalEntryPhase.TownReady })
            return;
        var state = (await store.ReadElvenmereAsync(accountKey, token)).NormalizeForWeek(ComputeResetWeekKey(nowUtc));
        if (state.WeeklyClearFloor == 0)
            return;
        await AdvanceClearQuestsAsync(context, sequence, quests, state.WeeklyClearFloor, token);
    }

    internal static async ValueTask AdvanceClearQuestsAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        int clearedFloor,
        CancellationToken token)
    {
        if (quests is null || clearedFloor <= 0)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || !LocalEntryRules.Owns(account, context.Session.Id))
            return;
        bool changed = false;
        foreach (var pair in character.Gameplay.Quests.Active)
        {
            var quest = quests.Get(pair.Key);
            if (quest is null || !Client110ElvenmereQuestRules.SatisfiedByFloor(quest, clearedFloor))
                continue;
            if (pair.Value.Remaining.IsDefaultOrEmpty || pair.Value.Remaining[0] == 0)
                continue;
            var effect = await context.Session.SubmitAsync(new LocalQuestTriggerCommand(quest.Id, 0, 0), token);
            if (effect.Outcome is LocalGameplayOutcome
                {
                    Result: LocalGameplayStatus.Progressed or LocalGameplayStatus.Unchanged,
                    Account.Selected: { } updated
                })
            {
                character = updated;
                changed = true;
            }
        }
        if (changed)
            await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context, sequence, character, quests, null, token);
    }

    private static ushort AllocateDummyActorKeyLocked(AccountProgress state)
    {
        ushort key = state.NextDummyActorKey;
        if (key is < MinDummyActorKey or > MaxDummyActorKey)
            key = MinDummyActorKey;
        state.NextDummyActorKey = key >= MaxDummyActorKey ? MinDummyActorKey : (ushort)(key + 1);
        return key;
    }

    private static byte[] SnapshotNotice(AccountProgress state, byte? floorOverride = null)
    {
        lock (state.SyncRoot)
        {
            byte effectiveStart = state.StartFloor != 0 ? state.StartFloor : state.PendingStartFloor;
            return Client110ElvenmerePackets.InfoNotice(
                effectiveStart,
                state.WeeklyClearFloor,
                floorOverride ?? state.CurrentFloor,
                state.WeeklyRewards,
                state.SeasonRewards);
        }
    }

    private static ValueTask SendInfoNoticeAsync(RouteContext context, ushort sequence, AccountProgress state, CancellationToken token, byte? floorOverride = null)
        => context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient, 0, Client110ElvenmerePackets.InfoNoticeOpcode, sequence, SnapshotNotice(state, floorOverride)), token);

    private static ValueTask SendUnassignMonsterAddAsync(RouteContext context, ushort sequence, ushort actorKey, uint monsterId, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient, 0, Client110ElvenmerePackets.UnassignMonsterAddNoticeOpcode, sequence,
            Client110ElvenmerePackets.UnassignMonsterAdd(actorKey, monsterId)), token);

    private static ValueTask SendEmptyDropNoticeAsync(RouteContext context, ushort sequence, ushort deadActor, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient, 0, 38, sequence,
            Client110DungeonPackets.DropsN38(deadActor)), token);

    private static async ValueTask<bool> TryDeliverRewardItemAsync(
        RouteContext context,
        ushort sequence,
        RuntimeState runtime,
        uint itemId,
        uint count,
        string deliveryKey,
        string title,
        string message,
        DateTimeOffset nowUtc,
        CancellationToken token)
    {
        if (itemId == 0 || count == 0)
            return false;

        if (runtime.ItemTemplates is null)
            return true;

        try
        {
            runtime.PrepareItems?.Invoke([itemId]);
        }
        catch
        {
            // Ignore prepare failures when template is already cached or unavailable.
        }

        if (runtime.ItemTemplates.Get(itemId) is not { } template || !LocalItemRules.ValidTemplate(template))
            return false;

        var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        if (template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
        {
            for (uint i = 0; i < count; i++)
                attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                    template, 1, nowUtc, Client110LegionPreBakalModule.DeterministicQualitySeed(deliveryKey, (int)i)));
        }
        else
        {
            uint stackLimit = Math.Max(1u, template.StackLimit);
            uint remaining = count;
            while (remaining > 0)
            {
                uint take = Math.Min(remaining, stackLimit);
                attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(template, take, nowUtc));
                remaining -= take;
            }
        }

        if (attachments.Count == 0)
            return false;

        var draft = new LocalSystemMailDraft("艾尔文泪湖", title, message, Gold: 0, attachments.ToImmutable());
        uint createdUnix = checked((uint)Math.Clamp(nowUtc.ToUnixTimeSeconds(), 1, uint.MaxValue));
        try
        {
            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var res = await context.Session.SubmitAsync(
                new LocalSystemMailCommand(deliveryKey, draft, createdUnix, PreferDirectBag: true), token);
            if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } delivered)
            {
                await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, delivered, token);
                return true;
            }
        }
        catch (Exception ex)
        {
            await context.RecordResultAsync("Client110ElvenmereRewardError", $"key={deliveryKey}; err={ex.Message}");
        }

        return false;
    }

    private static async ValueTask AwardFloorRewardsAsync(
        RouteContext context,
        ushort sequence,
        RuntimeState runtime,
        string accountKey,
        AccountProgress state,
        byte clearedFloor,
        DateTimeOffset nowUtc,
        CancellationToken token)
    {
        if (clearedFloor is < 1 or > 100)
            return;

        bool needWeekly;
        bool needSeason;
        int weekKey;
        var (weeklyItemId, weeklyCount) = WeeklyRewardForFloor(clearedFloor);
        var (seasonItemId, seasonCount) = SeasonRewardForFloor(clearedFloor);

        lock (state.SyncRoot)
        {
            weekKey = state.WeekKey;
            needWeekly = weeklyItemId != 0 && weeklyCount != 0 && state.WeeklyRewards[clearedFloor - 1] == 0;
            needSeason = seasonItemId != 0 && seasonCount != 0 && state.SeasonRewards[clearedFloor - 1] == 0;
        }

        bool weeklyOk = false;
        if (needWeekly)
        {
            string weeklyKey = $"elvenmere:weekly:{accountKey}:{weekKey}:f{clearedFloor}";
            weeklyOk = await TryDeliverRewardItemAsync(
                context,
                sequence,
                runtime,
                weeklyItemId,
                weeklyCount,
                weeklyKey,
                $"艾尔文泪湖第 {clearedFloor} 层每周奖励",
                $"通关艾尔文泪湖第 {clearedFloor} 层获得每周奖励。",
                nowUtc,
                token);
        }

        bool seasonOk = false;
        if (needSeason)
        {
            string seasonKey = $"elvenmere:season:{accountKey}:s1:f{clearedFloor}";
            seasonOk = await TryDeliverRewardItemAsync(
                context,
                sequence,
                runtime,
                seasonItemId,
                seasonCount,
                seasonKey,
                $"艾尔文泪湖第 {clearedFloor} 层赛季奖励",
                $"首次通关艾尔文泪湖第 {clearedFloor} 层获得赛季奖励。",
                nowUtc,
                token);
        }

        bool changed = false;
        lock (state.SyncRoot)
        {
            if (state.StartFloor == 0)
            {
                state.StartFloor = state.PendingStartFloor is >= 1 and <= 100 ? state.PendingStartFloor : clearedFloor;
                changed = true;
            }
            if (clearedFloor > state.WeeklyClearFloor)
            {
                state.WeeklyClearFloor = clearedFloor;
                changed = true;
            }
            if (weeklyOk && state.WeeklyRewards[clearedFloor - 1] == 0)
            {
                state.WeeklyRewards[clearedFloor - 1] = 1;
                changed = true;
            }
            if (seasonOk && state.SeasonRewards[clearedFloor - 1] == 0)
            {
                state.SeasonRewards[clearedFloor - 1] = 1;
                changed = true;
            }
        }

        if (changed)
            await runtime.PersistAsync(accountKey, state, token);
    }

    private sealed class TeleportHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return new("Client110ElvenmereIgnored");

            Client110ElvenmereTeleportRequest req;
            try
            {
                req = Client110ElvenmerePackets.ReadTeleportRequest(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient, 1, Client110ElvenmerePackets.TeleportMapOpcode, packet.Sequence,
                    Client110ElvenmerePackets.TeleportRejected(1)), token);
                return new("Client110ElvenmereInvalidRequest", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (account?.Selected is null || run is null || run.Definition?.Id != DungeonId
                || run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
            {
                await context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient, 1, Client110ElvenmerePackets.TeleportMapOpcode, packet.Sequence,
                    Client110ElvenmerePackets.TeleportRejected(1)), token);
                return new("Client110ElvenmereRejected", "Not in active Elvenmere dungeon");
            }

            var nowUtc = runtime.Clock();
            var state = await runtime.GetOrLoadAsync(account.Account, nowUtc, token);

            // mode=1 是客户端在收到 N2201(0xFF) 切 state=2 后发出的回等候室结算请求：
            // DNF.exe 0xebb960/0xebbcb0 实证：state=2 下客户端会从 [mgr+0x228] 在等候室刷出 109014527 (FinalClearDummy)，
            // 1.5s 后弹出 0x214 结算窗口，玩家关闭 0x214 窗口后自动处决 109014527 上报 C39 完成副本通关！
            if (req.Mode == Client110ElvenmerePackets.TeleportModeReturnWaitingRoom)
            {
                ushort returnClearDummy;
                lock (state.SyncRoot)
                {
                    state.CurrentFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                    state.PendingFloorDummyActorKey = 0;
                    if (state.PendingClearDummyActorKey == 0)
                        state.PendingClearDummyActorKey = AllocateDummyActorKeyLocked(state);
                    returnClearDummy = state.PendingClearDummyActorKey;
                }

                await SendUnassignMonsterAddAsync(context, packet.Sequence, returnClearDummy, DungeonClearDummyMonsterId, token);
                await context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient, 1, Client110ElvenmerePackets.TeleportMapOpcode, packet.Sequence,
                    Client110ElvenmerePackets.TeleportAccepted()), token);
                string returnDetail = $"mode=1; map={req.TargetMapId}; group={req.BattleGroupType}; clearDummy={returnClearDummy}";
                await context.RecordResultAsync("Client110ElvenmereReturnWaitingRoom", returnDetail);
                return new("Client110ElvenmereReturnWaitingRoom", returnDetail);
            }

            // mode=0：玩家走近传送门主动请求进入首层或下一战斗层。
            byte? fallbackClearedFloor = null;
            byte targetFloor;
            ushort floorDummyActorKey = 0;
            ushort clearDummyActorKey = 0;
            bool reachEnd = false;
            bool persistStartFloor = false;

            lock (state.SyncRoot)
            {
                if (state.CurrentFloor is Client110ElvenmerePackets.WaitingRoomFloor or Client110ElvenmerePackets.ChallengeEndFloor)
                {
                    if (state.WeeklyClearFloor >= 100)
                    {
                        reachEnd = true;
                        targetFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                        state.CurrentFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                        clearDummyActorKey = AllocateDummyActorKeyLocked(state);
                        state.PendingClearDummyActorKey = clearDummyActorKey;
                        state.PendingFloorDummyActorKey = 0;
                    }
                    else
                    {
                        if (state.WeeklyClearFloor > 0)
                        {
                            targetFloor = (byte)(state.WeeklyClearFloor + 1);
                            if (state.StartFloor == 0)
                            {
                                state.StartFloor = 1;
                                persistStartFloor = true;
                            }
                        }
                        else
                        {
                            targetFloor = ResolveStartFloor(req.BattleGroupType, run.Definition.ChallengeStage);
                            if (state.StartFloor != targetFloor)
                            {
                                state.StartFloor = targetFloor;
                                persistStartFloor = true;
                            }
                        }
                        state.PendingStartFloor = state.StartFloor;
                        state.CurrentFloor = targetFloor;
                        floorDummyActorKey = AllocateDummyActorKeyLocked(state);
                        state.PendingFloorDummyActorKey = floorDummyActorKey;
                        state.PendingClearDummyActorKey = 0;
                    }
                }
                else
                {
                    byte current = state.CurrentFloor is >= 1 and <= 100 ? state.CurrentFloor : (byte)1;
                    // 若该层假人 C39 尚未触发发奖，这里顺带补齐，确保绝不漏层奖励。
                    if (state.WeeklyRewards[current - 1] == 0
                        || (SeasonRewardForFloor(current).ItemId != 0 && state.SeasonRewards[current - 1] == 0))
                    {
                        fallbackClearedFloor = current;
                    }

                    if (current >= 100)
                    {
                        reachEnd = true;
                        targetFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                        state.CurrentFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                        clearDummyActorKey = AllocateDummyActorKeyLocked(state);
                        state.PendingClearDummyActorKey = clearDummyActorKey;
                        state.PendingFloorDummyActorKey = 0;
                    }
                    else
                    {
                        targetFloor = (byte)(current + 1);
                        state.CurrentFloor = targetFloor;
                        floorDummyActorKey = AllocateDummyActorKeyLocked(state);
                        state.PendingFloorDummyActorKey = floorDummyActorKey;
                        state.PendingClearDummyActorKey = 0;
                    }
                }
            }

            if (persistStartFloor)
                await runtime.PersistAsync(account.Account, state, token);

            if (fallbackClearedFloor is { } cleared)
                await AwardFloorRewardsAsync(context, packet.Sequence, runtime, account.Account, state, cleared, nowUtc, token);

            // 严格顺序（DNF.exe 0xebe8a0 实证）：必须先发 N2201(body[2]=targetFloor) 与 N2202，最后发 ACK2014！
            // 因为 0xebe8a0 收到 ACK2014 时会立即读取 [mgr+0x8a](N2201.body[2]) 决定切层目标与特效。
            if (reachEnd)
            {
                await SendInfoNoticeAsync(context, packet.Sequence, state, token, Client110ElvenmerePackets.ChallengeEndFloor);
                await SendUnassignMonsterAddAsync(context, packet.Sequence, clearDummyActorKey, DungeonClearDummyMonsterId, token);
                await context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient, 1, Client110ElvenmerePackets.TeleportMapOpcode, packet.Sequence,
                    Client110ElvenmerePackets.TeleportAccepted()), token);
            }
            else
            {
                await SendInfoNoticeAsync(context, packet.Sequence, state, token, targetFloor);
                await SendUnassignMonsterAddAsync(context, packet.Sequence, floorDummyActorKey, FloorClearDummyMonsterId, token);
                await context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient, 1, Client110ElvenmerePackets.TeleportMapOpcode, packet.Sequence,
                    Client110ElvenmerePackets.TeleportAccepted()), token);
            }

            string detail = $"mode={req.Mode}; map={req.TargetMapId}; group={req.BattleGroupType}; cleared={fallbackClearedFloor}; next={targetFloor}; dummy={floorDummyActorKey}";
            await context.RecordResultAsync("Client110ElvenmereTeleported", detail);
            return new("Client110ElvenmereTeleported", detail);
        }
    }

    private sealed class LifecycleWrapper(IFrameHandler inner, RuntimeState runtime, ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            if (packet.Opcode == 39)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (run is { Phase: LocalDungeonPhase.Ready, Definition.Id: DungeonId } && account?.Selected is not null)
                {
                    return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        uint killedActor;
                        try
                        {
                            killedActor = Client110DungeonPackets.ReadMonsterDeath(packet.Body).ActorKey;
                        }
                        catch (ProtocolException)
                        {
                            return new("Client110ElvenmereDynamicKillIgnored");
                        }

                        // DNF.exe 0x3fc3690 -> 0x3fc71ac 铁律：110CN 怪物对象仅在收到 N38(deadActor) 时调用 vtable+0x140 Destroy(0) 移出场景列表；
                        // ACK39(0x3f4e2a0) 成功分支为空 ret，若漏发 N38 则 109014526 永不销毁、0xeb9c10 永不跳入 0xebadde 开启传送门 109084535！
                        if (killedActor is > 0 and < ushort.MaxValue)
                            await SendEmptyDropNoticeAsync(context, packet.Sequence, (ushort)killedActor, token);

                        var nowUtc = runtime.Clock();
                        var state = await runtime.GetOrLoadAsync(account.Account, nowUtc, token);
                        byte? floorCleared = null;
                        bool finishedAllFloors = false;
                        bool finalClearDummyExecuted = false;

                        lock (state.SyncRoot)
                        {
                            if (killedActor != 0 && killedActor == state.PendingFloorDummyActorKey)
                            {
                                state.PendingFloorDummyActorKey = 0;
                                if (state.CurrentFloor is >= 1 and <= 100)
                                {
                                    floorCleared = state.CurrentFloor;
                                    if (state.CurrentFloor >= 100)
                                    {
                                        finishedAllFloors = true;
                                        state.CurrentFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                                    }
                                }
                            }
                            else if (killedActor != 0 && killedActor == state.PendingClearDummyActorKey)
                            {
                                state.PendingClearDummyActorKey = 0;
                                state.CurrentFloor = Client110ElvenmerePackets.WaitingRoomFloor;
                                finalClearDummyExecuted = true;
                            }
                        }

                        if (floorCleared is { } cleared)
                        {
                            await AwardFloorRewardsAsync(context, packet.Sequence, runtime, account.Account, state, cleared, nowUtc, token);
                            await SendInfoNoticeAsync(
                                context,
                                packet.Sequence,
                                state,
                                token,
                                finishedAllFloors ? Client110ElvenmerePackets.ChallengeEndFloor : cleared);
                            string clearDetail = $"floor={cleared}; finished={finishedAllFloors}";
                            await context.RecordResultAsync("Client110ElvenmereFloorCleared", clearDetail);
                            await AdvanceClearQuestsAsync(context, packet.Sequence, quests, cleared, token);
                            return new("Client110ElvenmereFloorCleared", clearDetail);
                        }

                        if (finalClearDummyExecuted)
                        {
                            // 玩家已在等候室关闭 0x214 最终结算窗口并自动处决 109014527（满足 Elvenmere.dgn [hunt boss] 109014527 1）：
                            // 下发 N31(0B) 触发客户端 0x3fb7080 冻结副本时钟、开启右上角 0x9b EPLP「返回城镇」按钮并刷出德利拉。
                            await context.SendAsync(PacketCodec.EncodeGame(
                                PacketDirection.ServerToClient, 0, 31, packet.Sequence,
                                Client110DungeonPackets.DungeonClearedNoticeN31()), token);
                            await context.RecordResultAsync("Client110ElvenmereDungeonCleared", $"actor={killedActor}");
                            return new("Client110ElvenmereDungeonCleared", $"actor={killedActor}");
                        }

                        return new("Client110ElvenmereDynamicKillAccepted");
                    });
                }
            }

            if (packet.Opcode == 117)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                if (run is { Phase: LocalDungeonPhase.Ready, Definition.Id: DungeonId })
                {
                    return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        ushort actor = LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body).Actor;
                        await context.SendAsync(PacketCodec.EncodeGame(
                            PacketDirection.ServerToClient, 0, 115, packet.Sequence,
                            LocalDungeonSettlementPackets.ObjectConfirmed(actor)), token);
                        return new("Client110ElvenmereObjectConfirmed", $"actor={actor}");
                    });
                }
            }

            if (packet.Opcode == 46)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (run is { Phase: LocalDungeonPhase.Ready, Definition.Id: DungeonId } && account?.Selected is { } character)
                {
                    return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        var nowUtc = runtime.Clock();
                        var state = await runtime.GetOrLoadAsync(account.Account, nowUtc, token);
                        await context.SendAsync(PacketCodec.EncodeGame(
                            PacketDirection.ServerToClient, 0, 37, packet.Sequence,
                            LocalEntryModule.CharacterState(character)), token);
                        await context.SendAsync(PacketCodec.EncodeGame(
                            PacketDirection.ServerToClient, 0, 36, packet.Sequence,
                            Client110EntryPackets.Fatigue(LocalEntryModule.View(character))), token);
                        await SendInfoNoticeAsync(context, packet.Sequence, state, token, Client110ElvenmerePackets.WaitingRoomFloor);
                        return new("Client110ElvenmereClearObserved");
                    });
                }
            }

            var result = await inner.HandleAsync(packet, context, token);

            if (packet.Opcode == 40)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (run is { Phase: LocalDungeonPhase.Ready, Definition.Id: DungeonId } && account?.Selected is not null)
                {
                    await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        var state = await runtime.GetOrLoadAsync(account.Account, runtime.Clock(), token);
                        bool inBattleFloor;
                        lock (state.SyncRoot)
                        {
                            inBattleFloor = state.CurrentFloor is >= 1 and <= 100;
                            if (inBattleFloor)
                            {
                                state.CurrentFloor = Client110ElvenmerePackets.ChallengeEndFloor;
                                state.PendingFloorDummyActorKey = 0;
                            }
                        }

                        // Elvenmere.dgn 声明 [die countdown] 0（不可用复活币）：
                        // 战斗层阵亡时推送 N2201(0xFF)，驱动客户端切 state=2 发 C2014(mode=1) 回等候室原地复活(0xebc8fe)并弹出 0x214 结算窗。
                        if (inBattleFloor)
                            await SendInfoNoticeAsync(context, packet.Sequence, state, token, Client110ElvenmerePackets.ChallengeEndFloor);
                        return result;
                    });
                }
            }
            else if (packet.Opcode == 37)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if (run is { Phase: LocalDungeonPhase.Ready, Definition.Id: DungeonId } && account?.Selected is not null)
                {
                    await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        var state = await runtime.GetOrLoadAsync(account.Account, runtime.Clock(), token);
                        lock (state.SyncRoot)
                        {
                            if (state.WeeklyClearFloor == 0 && run.Definition.ChallengeStage is >= 1 and <= 100)
                                state.PendingStartFloor = (byte)run.Definition.ChallengeStage;
                            else if (state.WeeklyClearFloor > 0 && state.StartFloor == 0)
                                state.PendingStartFloor = 1;
                            else
                                state.PendingStartFloor = state.StartFloor;
                            state.CurrentFloor = Client110ElvenmerePackets.WaitingRoomFloor;
                            state.PendingFloorDummyActorKey = 0;
                            state.PendingClearDummyActorKey = 0;
                        }
                        // 严禁发 0xFF！等候室初始态必须发 currentFloor=0，等待玩家走近传送门发 C2014(mode=0)。
                        await SendInfoNoticeAsync(context, packet.Sequence, state, token, Client110ElvenmerePackets.WaitingRoomFloor);
                        return result;
                    });
                }
            }
            else if (packet.Opcode is 15 or 34 or 36)
            {
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                bool atElvenmere = account?.Selected is { Town: TownId, Area: AreaId }
                    || (packet.Opcode == 15 && run is { Phase: LocalDungeonPhase.Selecting, Gate: GateId });
                if (atElvenmere && account is not null)
                {
                    await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                    {
                        var state = await runtime.GetOrLoadAsync(account.Account, runtime.Clock(), token);
                        await SendInfoNoticeAsync(context, packet.Sequence, state, token, Client110ElvenmerePackets.WaitingRoomFloor);
                        return result;
                    });
                }
            }

            return result;
        }
    }
}
