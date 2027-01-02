using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110DungeonModule
{
    // Presentation only: one warning key per live session, never a pickup or
    // wallet owner. Calls already run inside the session projection gate. Keep
    // every ACK43; suppress only repeated modal N488 for an unchanged full wallet.
    private sealed record GoldPickupWarning(Guid Run,ushort Character,long Gold,long Limit);
    private sealed class PickupWarningState { public GoldPickupWarning? Gold; }
    private static readonly ConditionalWeakTable<GameSession,PickupWarningState> PickupWarnings=new();
    // -------------------------------------------------------------------------
    // 2. Delegated Combat & Monster Death (C39 -> N38 / N37 / N561 / N31)
    // -------------------------------------------------------------------------

    private sealed class CombatHandler(
        ILocalQuestCatalog? quests,
        Serve100.Infrastructure.Resources.Client110MonsterCollectionResourceLoader? monsterCollection = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.DungeonDeaths is { } batch && CanCollectDeathBatch(context))
                return await HandleBatchAsync(batch, context, token);

            return await HandleSingleFrameAsync(packet, context, token);
        }

        private async ValueTask<RouteResult> HandleSingleFrameAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var command = ParseDeathCommand(packet);
            var beforeMailIds = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Mailbox.Mails
                .Select(m => m.MailId).ToHashSet();

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalDungeonCombatOutcome
                ?? throw new ProtocolException("Unexpected 110CN delegated combat owner result");

            return await RecordAndProjectItemAsync(outcome, command, packet.Sequence, context, beforeMailIds, token);
        }

        private async ValueTask<RouteResult> HandleBatchAsync(LocalDungeonDeathDispatch batch, RouteContext context, CancellationToken token)
        {
            var packets = await batch.CollectAsync();
            if (packets.Count == 1)
                return await batch.ProjectAsync(0, () => HandleSingleFrameAsync(packets[0], context, token));

            var commands = packets.Select(ParseDeathCommand).ToImmutableArray();
            int offset = 0;
            RouteResult lastResult = new("LocalDungeonCombatAccepted");

            while (offset < commands.Length)
            {
                var beforeMailIds = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.Mailbox.Mails
                    .Select(m => m.MailId).ToHashSet();
                var slice = commands.Slice(offset, commands.Length - offset);
                var effect = await context.Session.SubmitAsync(new LocalDungeonDeathBatchCommand(slice), token);
                var batchOutcome = effect.Outcome as LocalDungeonDeathBatchOutcome
                    ?? throw new ProtocolException("Unexpected 110CN delegated combat batch owner result");

                int count = batchOutcome.Items.Length;
                if (count <= 0 || count > slice.Length)
                    throw new ProtocolException("Unexpected 110CN combat batch slice length");

                int lastGrowthIdx = -1, lastQuestIdx = -1, lastWatcherIdx = -1;
                if (count > 1)
                {
                    for (int k = 0; k < count; k++)
                    {
                        var item = batchOutcome.Items[k];
                        if (item.Result != LocalDungeonCombatStatus.Accepted)
                            continue;
                        if (item.LeveledUp || item.ExperienceAward > 0)
                            lastGrowthIdx = k;
                        if (item.QuestChanged)
                            lastQuestIdx = k;
                        if (item.Run.Definition?.Watcher is not null)
                            lastWatcherIdx = k;
                    }
                }

                for (int k = 0; k < count; k++)
                {
                    int localIndex = k;
                    int packetIndex = offset + k;
                    var itemOutcome = batchOutcome.Items[localIndex];
                    var itemCommand = commands[packetIndex];
                    ushort sequence = packets[packetIndex].Sequence;
                    bool suppressGrowth = count > 1 && localIndex < lastGrowthIdx;
                    bool suppressQuest = count > 1 && localIndex < lastQuestIdx;
                    bool suppressWatcher = count > 1 && localIndex < lastWatcherIdx;
                    bool drainPending = localIndex == count - 1;

                    lastResult = await batch.ProjectAsync(packetIndex, () => RecordAndProjectItemAsync(
                        itemOutcome,
                        itemCommand,
                        sequence,
                        context,
                        beforeMailIds,
                        token,
                        drainPending: drainPending,
                        suppressGrowthNotice: suppressGrowth,
                        suppressQuestNotice: suppressQuest,
                        suppressWatcherNotice: suppressWatcher));
                }

                offset += count;
            }

            return lastResult;
        }

        private async ValueTask<RouteResult> RecordAndProjectItemAsync(
            LocalDungeonCombatOutcome outcome,
            LocalDungeonDeathCommand command,
            ushort sequence,
            RouteContext context,
            HashSet<long>? beforeMailIds,
            CancellationToken token,
            bool drainPending = true,
            bool suppressGrowthNotice = false,
            bool suppressQuestNotice = false,
            bool suppressWatcherNotice = false)
        {
            await context.RecordResultAsync("Client110DungeonCombat" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Run.RunId,
                outcome.Actor,
                command.ReportedOwnerKey,
                outcome.ExperienceAward,
                outcome.QuestChanged,
                outcome.DungeonClearCommitted,
                outcome.Run.DungeonCleared,
                Drops = outcome.Drops.Length,
                outcome.Reason
            }));

            if (LocalDungeonCombatRules.IsGrandineStoneCode(command.ActorKey)
                && outcome.Run.Room is { } room
                && outcome.Run.Definition is { Id: 104 or 7136 or 7137 } dungeon)
            {
                await context.RecordResultAsync("Client110GrandineBuildingReport", JsonSerializer.Serialize(new
                {
                    outcome.Run.RunId, Dungeon = dungeon.Id, room.MapId, room.X, room.Y,
                    command.ActorKey, AfterClear = outcome.Run.ClearedRooms.Contains((room.X, room.Y)),
                    Result = outcome.Result.ToString(), outcome.Reason
                }));
            }

            if (outcome.Result == LocalDungeonCombatStatus.Rejected)
            {
                ushort actorKey = command.ActorKey <= ushort.MaxValue ? (ushort)command.ActorKey : ushort.MaxValue;
                await SendReplyAsync(context, 39, sequence,
                    Client110DungeonPackets.MonsterDeathRejected(4, actorKey), token);
                return new("LocalDungeonCombatRejected", outcome.Reason);
            }

            await ProjectCombatAsync(
                outcome,
                quests,
                context,
                sequence,
                token,
                drainPending: drainPending,
                beforeMailIds: beforeMailIds,
                suppressGrowthNotice: suppressGrowthNotice,
                suppressQuestNotice: suppressQuestNotice,
                suppressWatcherNotice: suppressWatcherNotice,
                monsterCollection: monsterCollection);
            return new("LocalDungeonCombat" + outcome.Result, outcome.Reason);
        }

        private static LocalDungeonDeathCommand ParseDeathCommand(WirePacket packet)
        {
            var report = Client110DungeonPackets.ReadMonsterDeath(packet.Body);

            // Serve100.Game validates canonical 74+14*n C39 receipts (70+14*n + 4B OpaqueTrailer).
            // Live 110CN clients append the 4B trailer in pre-send hook 0x4371d50 (already 74+14*n);
            // zero-extend only when a compact 70+14*n frame arrives without the trailer.
            ImmutableArray<byte> canonicalBody;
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

            return new LocalDungeonDeathCommand(report.ActorKey, report.ReportedOwnerKey, canonicalBody);
        }

        private static bool CanCollectDeathBatch(RouteContext context)
            => context.SharedDungeonHandler is null
                && LocalDungeonCombatExecutor.CanBatchDeaths(context.Session.Snapshot.Get<LocalDungeonState>());
    }

    // Script.pvf 实证：
    // 1) 巴卡尔攻坚战 15 张非终结战斗/走廊图（100003150..100003164，含三巨龙、三龙女、四守门将与五走廊）均声明 [ignore default dungeon clear]；
    // 2) 代号：盖波加 F4（100003325，gaebolg_hangar_f4.dgn）同样声明 [ignore default dungeon clear]，通关动画与退图由 N2361(state=3,subState=1) -> C1645 驱动。
    // DNF.exe 0x3fb7080 (N31) -> 0x4a02f90 -> CTimer::Pause(0x5a14dc0, Dungeon+0x148) 会在收到 N31 时立刻冻结副本时钟并置已通关态，
    // 导致依赖 DUNGEON 计时器的 ACT（如巴卡尔雷龙托内尔或盖波加 Final_ClearDummy proc.act）停表失效。
    internal static bool SuppressDungeonClearNoticeN31(uint? dungeonId)
        => dungeonId is (>= 100003150u and <= 100003164u)
            or LocalDungeonCombatRules.GaeBolgF4DungeonId
            or Client110AdvancedClearCards.MeisterPhase1DungeonId;

    private static bool ClearedQuestElevator(LocalDungeonState run, ushort actor)
    {
        if (run.Definition?.Id != 53 || run.Scene is not { MapId: 76384 } room)
            return false;
        int index = actor - LocalDungeonNavigation.SceneActorBase(run);
        return (uint)index < (uint)room.Monsters.Length
            && room.Monsters[index] is { Code: 56716, SpecialPassiveObjectIndex: 0 }
            && run.DeadActors.Contains(actor) && LocalDungeonCombatRules.RoomCleared(run, room);
    }

    // Projection only. C39 and the later C117 have different route contexts,
    // but share one ordered session. Never carry a send across a reconnect.
    private sealed record CombatClearNotice(Guid RunId, long Epoch, ushort Character, uint? Dungeon);
    private static readonly ConditionalWeakTable<GameSession, CombatClearNotice> CombatClearNotices = new();

    private static bool CombatAlreadySentClear(GameSession session, LocalDungeonState run)
        => CombatClearNotices.TryGetValue(session, out var sent) && sent.RunId == run.RunId
            && sent.Epoch == run.Epoch && sent.Character == run.CharacterId && sent.Dungeon == run.Definition?.Id;

    internal static async ValueTask ProjectCombatAsync(
        LocalDungeonCombatOutcome outcome,
        ILocalQuestCatalog? quests,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        bool drainPending = true,
        HashSet<long>? beforeMailIds = null,
        bool suppressGrowthNotice = false,
        bool suppressQuestNotice = false,
        bool suppressWatcherNotice = false,
        Serve100.Infrastructure.Resources.Client110MonsterCollectionResourceLoader? monsterCollection = null,
        RouteContext? autoPickupLiveContext = null)
    {
        if (outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))
            return;

        // Grandine's N29 attachment is released by the client when its parent
        // breaks. The C39 template code is not a scene actor for N38.
        bool grandine = outcome.ProvenanceVersion == LocalDungeonCombatRules.GrandineGroundVersion;
        bool skipActorNotice = outcome.Actor == 0 || LocalDungeonCombatRules.IsWidePassiveWire(outcome) || grandine;
        var notices = new List<(ushort Opcode, byte[] Body)>();
        bool clearNoticeSent = false;

        if (!skipActorNotice)
        {
            var drops = outcome.Result == LocalDungeonCombatStatus.Accepted
                ? outcome.Drops.Select(WireDrop110).ToArray()
                : [];
            notices.Add((38, Client110DungeonPackets.DropsN38(outcome.Actor, drops, outcome.Account.Selected!.Id)));
        }
        else if (outcome.Result == LocalDungeonCombatStatus.Replay && quests is not null && outcome.Assets is { } replayAssets)
        {
            notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                BuildActiveQuestsN561(outcome.Account.Selected!, replayAssets, quests, inDungeon: true)));
        }

        if (LocalOculusModule.NamedDeathRooms(outcome, context.Session.Snapshot.Get<LocalOculusState>()) is { } namedRooms)
            notices.Add((1770, namedRooms));

        if (outcome.Result == LocalDungeonCombatStatus.Accepted)
        {
            var character = outcome.Account.Selected!;
            if (ClearedQuestElevator(outcome.Run, outcome.Actor))
                notices.Add((Client110DungeonPackets.VillageElevatorNoticeOpcode, Client110DungeonPackets.VillageElevatorN254(1)));
            if (!suppressWatcherNotice && outcome.Run.Definition?.Watcher is not null)
                notices.Add((LocalWatcherPackets.SyncGaugeOpcode110, LocalWatcherPackets.SyncGauge([new(character.Id, LocalWatcherGaugeRules.Read(character.Gameplay))])));
            bool sendGrowth = !suppressGrowthNotice && (outcome.LeveledUp || outcome.ExperienceAward > 0);
            if (sendGrowth)
                notices.Add((37, LocalEntryModule.CharacterState(character)));

            if (outcome.PetGrowth is { } petGrowth)
                notices.Add((102, LocalPetGrowthPackets.Experience(petGrowth.Level, petGrowth.Mode, petGrowth.Experience, maximumLevel: 100)));

            if (!suppressQuestNotice && outcome.QuestChanged && quests is not null && outcome.Assets is { } questAssets)
                notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                    BuildActiveQuestsN561(character, questAssets, quests, inDungeon: true)));

            if (outcome.Run.DungeonCleared && outcome.Run.Definition?.Tournament is { } tournament)
                notices.Add((374, LocalTournamentPackets.ClearReward(tournament.RewardItem)));

            if (outcome.Oculus is { Phase: LocalOculusPhase.Running, Coins: not null } oculusParty)
                notices.Add((1771, LocalOculusModule.RunningState(oculusParty)));

            if (outcome.DungeonClearCommitted)
            {
                if (outcome.Run.Definition is { } rubyDef
                    && LocalRubyCurse.Supported(rubyDef.Id)
                    && outcome.Assets is { } rubyClearAssets)
                {
                    notices.AddRange(LocalRubyProjection.Packets(rubyClearAssets, outcome.Run));
                }
                if (outcome.Run.WeiyangEntry is null && !SuppressDungeonClearNoticeN31(outcome.Run.Definition?.Id))
                {
                    notices.Add((31, Client110DungeonPackets.DungeonClearedNoticeN31()));
                    clearNoticeSent = true;
                }
                if (outcome.Run.Definition?.Id == LocalDungeonCombatRules.ArbitratorDungeonId)
                {
                    notices.Add((Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode,
                        Client110AdvancedDungeonPackets.N2441ArbitratorGauge(
                            checked((uint)LocalArbitratorGaugeRules.Read(character.Gameplay)))));
                }
                if (outcome.Run.Definition is { MistAnomalyActive: false } mistClearDef
                    && LocalMistHellpartyRules.IsMistDungeon(mistClearDef.Id)
                    && !string.IsNullOrWhiteSpace(outcome.Account.Account))
                {
                    int partySize = Math.Max(1, outcome.Run.PartyCombatMembers.Length);
                    var afterMist = await LocalMistHellpartyRules.AdvanceAccountOnClearAsync(
                        AdvancedDungeonStore, outcome.Account.Account, DateTimeOffset.UtcNow, partySize, token);
                    notices.Add((Client110AdvancedDungeonPackets.MistHellpartyValueNoticeOpcode,
                        Client110AdvancedDungeonPackets.N2427MistHellpartyValue(
                            checked((uint)afterMist.Gauge), afterMist.UsedRewards)));
                }
                if (outcome.Run.Definition is { } assaultClearDef
                    && LocalHarlemHellRules.IsAssaultDungeon(assaultClearDef.Id)
                    && !string.IsNullOrWhiteSpace(outcome.Account.Account))
                {
                    var assaultNow = DateTimeOffset.UtcNow;
                    var afterAssault = await LocalHarlemHellRules.RecordAssaultClearAsync(
                        AdvancedDungeonStore, outcome.Account.Account, character.Id, assaultClearDef.Id, assaultNow, token);
                    var (_, assaultWeekday) = LocalHarlemHellRules.CurrentAssaultDayAndWeekday(assaultNow);
                    notices.Add((Client110DungeonPackets.AssaultModeDailyInfoNoticeOpcode,
                        Client110DungeonPackets.AssaultModeDailyInfoN1524(
                            afterAssault.NormalClears, afterAssault.HiddenClears, assaultWeekday)));
                }
            }
        }

        if (outcome.QuestItemsChanged && outcome.Assets is { } itemAssets)
        {
            notices.Add((13, BuildBagN13(itemAssets)));
            if (outcome.Result == LocalDungeonCombatStatus.Replay && quests is not null)
                notices.Add((Client110QuestPackets.ActiveQuestsOpcode,
                    BuildActiveQuestsN561(outcome.Account.Selected!, itemAssets, quests, inDungeon: true)));
        }

        if (outcome.Result == LocalDungeonCombatStatus.Accepted && outcome.SuddenMissionReward is { } suddenReward)
        {
            if (suddenReward.DeliveredToInventory && !outcome.QuestItemsChanged && outcome.Assets is { } smAssets)
                notices.Add((13, BuildBagN13(smAssets)));
            notices.Add((Client110DungeonPackets.SuddenDungeonMissionResultOpcode,
                Client110DungeonPackets.SuddenDungeonMissionResultN2175(
                    isSuccess: true,
                    deliveredToInventory: suddenReward.DeliveredToInventory,
                    suddenReward.Items.Select(r => (r.ItemId, r.Count)).ToArray())));
        }

        var frames = notices
            .Select(n => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, n.Opcode, sequence, n.Body))
            .ToArray();
        for (int i = 0; i < frames.Length; i++)
        {
            await context.SendAsync(frames[i], token);
            if (notices[i].Opcode == 31 && outcome.Run.RunId != Guid.Empty)
                CombatClearNotices.AddOrUpdate(context.Session, new(outcome.Run.RunId, outcome.Run.Epoch,
                    outcome.Run.CharacterId, outcome.Run.Definition?.Id));
        }

        if (outcome.Run.Definition?.Id == 53 && outcome.Run.Scene is { MapId: 16408 or 76384 } elevator)
            await context.RecordResultAsync("Client110VillageElevatorCombat", JsonSerializer.Serialize(new
            {
                elevator.MapId, outcome.Actor, outcome.Result, outcome.Run.VillageElevator
            }));

        // The last break may unlock earlier reservations without adding any new drop.
        if (outcome.Result == LocalDungeonCombatStatus.Accepted
            && (grandine || !skipActorNotice && !outcome.Drops.IsDefaultOrEmpty))
        {
            Client110AvatarAutoPickup.ScheduleAfterDrops(autoPickupLiveContext ?? context, outcome.Run, outcome.Account.Selected);
        }
        if (grandine)
            return; // Never re-enter settlement or monster cleanup for an attachment.

        if (outcome.Result == LocalDungeonCombatStatus.Accepted
            && !skipActorNotice
            && monsterCollection is not null
            && outcome.Run.Definition is { } mcDef
            && outcome.Run.Room is { } mcRoom)
        {
            try
            {
                int monsterIndex = outcome.Actor - LocalDungeonNavigation.ActorBase(outcome.Run);
                if (monsterIndex >= 0 && monsterIndex < mcRoom.Monsters.Length && !mcRoom.Monsters[monsterIndex].Dummy)
                {
                    await Client110MonsterCollectionModule.TryGrantDungeonKillDropAsync(
                        context, sequence, mcDef.Id, mcDef.Difficulty, mcRoom.Monsters[monsterIndex].Code, monsterCollection, token);
                }
            }
            catch
            {
                // Monster collection drop failure must never disrupt dungeon combat flow.
            }
        }

        if (outcome.Result == LocalDungeonCombatStatus.Accepted
            && LocalOperationHopeMission.NewlyCompleted(outcome.Run, outcome.Actor) is > 0 and var hopeMission)
        {
            await SendReplyAsync(context, 33, sequence, LocalQuestsPackets.Triggered(hopeMission, 0), token);
        }

        if (outcome.Run.SharedPartyGeneration != Guid.Empty)
        {
            if (outcome.Result == LocalDungeonCombatStatus.Accepted && outcome.Run.DungeonCleared && outcome.Run.StormWrathWeek != 0)
                await ProjectStormWrathWeeklyAsync(outcome.Account, context, sequence, token);
            return;
        }

        long abaddonMailId = outcome.AbaddonMailId;
        if (abaddonMailId == 0 && outcome.Result == LocalDungeonCombatStatus.Accepted
            && outcome.Run.Definition?.Abaddon == true && outcome.Account.Selected is { } abaddonChar)
        {
            var newFloorMail = abaddonChar.Gameplay.Mailbox.Mails.FirstOrDefault(m =>
                m.DeliveryKey.StartsWith("abaddon-floor-mail:", StringComparison.Ordinal)
                && (beforeMailIds is null || !beforeMailIds.Contains(m.MailId)));
            if (newFloorMail is not null)
                abaddonMailId = newFloorMail.MailId;
        }
        if (outcome.Result == LocalDungeonCombatStatus.Accepted && abaddonMailId != 0)
        {
            await ProjectAbaddonMail110Async(outcome.Account, abaddonMailId, context, sequence, token);
            if (outcome.Assets is { } abaddonFloorAssets)
                await SendNoticeAsync(context, 13, sequence, BuildBagN13(abaddonFloorAssets), token);
        }

        if (outcome.Result == LocalDungeonCombatStatus.Accepted
            && outcome.SuddenMissionReward is { DeliveredToInventory: false, MailId: not 0 })
        {
            try
            {
                var alarmEffect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
                if (alarmEffect.Outcome is LocalMailAlarmOutcome { Plan: { } plan })
                {
                    if (plan.Count is { } count)
                        await SendNoticeAsync(context, 99, sequence, LocalMailPackets.AlarmCount(count), token);
                    await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
                }
            }
            catch (NotSupportedException)
            {
                // Minimal test harness without LocalMailboxPresentationExecutor.
            }
        }

        if (drainPending && context.Session.Snapshot.Get<LocalDungeonState>() is { } queued && queued.RunId == outcome.Run.RunId)
        {
            foreach (ushort pendingActor in queued.PendingBossCleanup.Keys.Order().ToArray())
            {
                var drained = await context.Session.SubmitAsync(new LocalDungeonDrainCleanupCommand(queued.RunId, pendingActor), token);
                var cleanup = drained.Outcome as LocalDungeonCombatOutcome
                    ?? throw new ProtocolException("Unexpected 110CN deferred cleanup result");
                if (cleanup.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))
                    break;
                await ProjectCombatAsync(cleanup, quests, context, sequence, token, drainPending: false);
            }
        }

        if (drainPending && context.Session.Snapshot.Get<LocalDungeonState>() is { PendingWisdomLayer: { } pendingLayer } layerRun
            && layerRun.RunId == outcome.Run.RunId)
        {
            var drained = await context.Session.SubmitAsync(
                new LocalDungeonDrainWisdomLayerCommand(layerRun.RunId, pendingLayer.Sequence), token);
            var layer = drained.Outcome as LocalDungeonOutcome
                ?? throw new ProtocolException("Unexpected 110CN deferred layer result");
            if (layer.Result == LocalDungeonStatus.RoomStarted)
                await SendRoomAsync(layer, context, pendingLayer.Sequence, token);
        }

        if (outcome.Run.DungeonCleared && LocalDungeonSettlementRules.CinematicClearSupported(outcome.Run))
        {
            var clear = await context.Session.SubmitAsync(new LocalDungeonCinematicClearCommand(), token);
            var settlement = clear.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Unexpected 110CN cinematic clear result");
            await context.RecordResultAsync("Client110DungeonCinematicClear" + settlement.Result, settlement.Reason);
            if (settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay
                or LocalDungeonSettlementStatus.Rejected)
            {
                await ProjectConfirmationAsync(settlement, context, sequence, token, emitClearNotice: !clearNoticeSent);
                clearNoticeSent = true;
            }
        }

        if (outcome.Result == LocalDungeonCombatStatus.Accepted && outcome.Run.DungeonCleared && outcome.Run.StormWrathWeek != 0)
            await ProjectStormWrathWeeklyAsync(outcome.Account, context, sequence, token);

        if (outcome.Run.DungeonCleared)
            await TryScriptedSettlementAsync(context, sequence, quests, token, emitClearNotice: !clearNoticeSent);

        if (outcome.Result == LocalDungeonCombatStatus.Accepted && outcome.Run.DungeonCleared
            && !outcome.Run.InCinematicLayer && outcome.ProvenanceVersion == LocalDungeonCinematicDestroy.Version
            && (outcome.Run.Room ?? outcome.Run.Definition?.Start) is { } movieRoom
            && movieRoom.Monsters.Length > 0 && movieRoom.Monsters.Any(m => m.BlocksRoom)
            && movieRoom.Monsters.Where(m => m.BlocksRoom).All(m => m.Dummy)
            && outcome.Run.Definition is { } movieDefinition
            && movieRoom.X == movieDefinition.BossX && movieRoom.Y == movieDefinition.BossY
            && outcome.Account.Selected is { } movieCharacter
            && context.Session.Snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(outcome.Account, outcome.Run) != true)
        {
            byte[] movieBody = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(movieBody, movieCharacter.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(movieBody.AsSpan(2), outcome.Actor);
            try
            {
                var entry = await context.Session.SubmitAsync(
                    new LocalDungeonBossConfirmationCommand(outcome.Actor, movieCharacter.Id, ImmutableArray.Create(movieBody)), token);
                var scripted = entry.Outcome as LocalDungeonSettlementOutcome
                    ?? throw new ProtocolException("Unexpected 110CN movie settlement owner result");
                if (scripted.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                {
                    await ProjectConfirmationAsync(scripted, context, sequence, token, emitClearNotice: !clearNoticeSent);
                    clearNoticeSent = true;
                }
            }
            catch (InvalidDataException)
            {
                // Best-effort synthesis for movie-destroyed dummy boss rooms.
            }
        }

        var committed = context.Session.Snapshot;
        if (outcome.Run.DungeonCleared
            && committed.Get<LocalAccountSnapshot>() is { } committedAccount
            && committed.Get<LocalDungeonState>() is { } committedRun
            && committed.Get<LocalDungeonPendingConfirmationState>()?.Current(committedAccount, committedRun) == true)
        {
            var confirmation = await context.Session.SubmitAsync(new LocalDungeonTryConfirmPendingCommand(), token);
            var settlement = confirmation.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Unexpected 110CN pending confirmation owner result");
            if (settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay
                or LocalDungeonSettlementStatus.Rejected)
            {
                await ProjectConfirmationAsync(settlement, context, sequence, token, emitClearNotice: !clearNoticeSent);
            }
        }
    }

    private static async ValueTask TryScriptedSettlementAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        CancellationToken token,
        bool emitClearNotice = true)
    {
        var snapshot = context.Session.Snapshot;
        var run = snapshot.Get<LocalDungeonState>();
        var room = run?.Room ?? run?.Definition?.Start;
        var account = snapshot.Get<LocalAccountSnapshot>();
        if (run is null || room is null || account?.Selected is not { } character
            || snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account, run) == true
            || quests is not null && LocalQuestsRules.HasPendingRoomObjective(character, quests, run, room)
            || LocalDungeonSettlementRules.ScriptedSettlementActor(run) is not { } target
            || LocalDungeonCombatRules.MixedStoryTerminalActor(run,room)==target
                && snapshot.Get<LocalAssetsSnapshot>()?.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run))==true)
        {
            return;
        }

        byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), target);
        try
        {
            var entry = await context.Session.SubmitAsync(
                new LocalDungeonBossConfirmationCommand(target, character.Id, ImmutableArray.Create(body)), token);
            var scripted = entry.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Unexpected 110CN scripted settlement owner result");
            if (scripted.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await ProjectConfirmationAsync(scripted, context, sequence, token, emitClearNotice: emitClearNotice);
        }
        catch (InvalidDataException)
        {
            // Non-blocking scripted clear synthesis is best-effort.
        }
    }

    private static async ValueTask TryForgottenForestSettlementAsync(
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        var run = snapshot.Get<LocalDungeonState>();
        var account = snapshot.Get<LocalAccountSnapshot>();
        var assets = snapshot.Get<LocalAssetsSnapshot>();
        if (run is not { Phase: LocalDungeonPhase.Ready, InCinematicLayer: true, DungeonCleared: true }
            || account?.Selected is not { } character || assets is null)
        {
            return;
        }

        bool pending = snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account, run) == true;
        try
        {
            if (LocalDungeonCombatRules.ForgottenForestClearVictim(account, assets, run) is not { } victim)
                return;
            byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(body, character.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), victim);
            SessionCommand command = pending
                ? new LocalDungeonTryConfirmPendingCommand()
                : new LocalDungeonBossConfirmationCommand(victim, character.Id, ImmutableArray.Create(body));
            var entry = await context.Session.SubmitAsync(command, token);
            var settlement = entry.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Unexpected 110CN Forgotten Forest settlement owner result");
            if (settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await ProjectConfirmationAsync(settlement, context, sequence, token);
        }
        catch (InvalidDataException)
        {
            // Non-blocking scripted clear synthesis is best-effort.
        }
    }

    internal static async ValueTask TryCinematicMovieSettlementAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog quests,
        CancellationToken token,
        bool questCallback)
    {
        var snapshot = context.Session.Snapshot;
        var run = snapshot.Get<LocalDungeonState>();
        var room = run?.Room ?? run?.Definition?.Start;
        var account = snapshot.Get<LocalAccountSnapshot>();
        if (run is not { Phase: LocalDungeonPhase.Ready, DungeonCleared: true }
            || run.Definition is not { } definition
            || room is null || room.CinematicLayer is null
            || room.X != definition.BossX || room.Y != definition.BossY
            || account?.Selected is not { } character
            || snapshot.Get<LocalAssetsSnapshot>() is null
            || snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account, run) == true
            || LocalQuestsRules.HasPendingRoomObjective(character, quests, run, room))
        {
            return;
        }

        if (!questCallback)
        {
            foreach (ushort id in character.Gameplay.Quests.Active.Keys)
            {
                if (quests.Get(id) is { Kind: LocalQuestKind.Cinematic, DungeonCinematicTarget: not null } quest
                    && quest.DestinationDungeons.Contains(checked((int)definition.Id)))
                {
                    return;
                }
            }
        }

        ushort? victim = null;
        int first = LocalDungeonNavigation.ActorBase(run);
        for (int i = 0; i < room.Monsters.Length; i++)
        {
            if (room.Monsters[i] is not { Type: 3, Dummy: false, BlocksRoom: true })
                continue;
            ushort actor = checked((ushort)(first + i));
            if (!run.DeadActors.Contains(actor))
                continue;
            if (victim is not null)
                return;
            victim = actor;
        }
        victim ??= LocalDungeonSettlementRules.ScriptedSettlementActor(run);
        if (victim is not { } target)
            return;

        byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), target);
        try
        {
            var entry = await context.Session.SubmitAsync(
                new LocalDungeonBossConfirmationCommand(target, character.Id, ImmutableArray.Create(body)), token);
            var settlement = entry.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("Unexpected 110CN cinematic settlement owner result");
            if (settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
                await ProjectConfirmationAsync(settlement, context, sequence, token);
        }
        catch (InvalidDataException)
        {
            // Non-blocking cinematic settlement synthesis is best-effort.
        }
    }

    // -------------------------------------------------------------------------
    // 3. Ground Pickup (C43 -> ACK43 + N39 + 188B N14 / N13)
    // -------------------------------------------------------------------------

    internal static LocalDungeonWireDrop WireDrop110(LocalDungeonGroundDrop drop)
    {
        var wire = LocalDungeonDropsModule.Wire(drop);
        // DNF.exe CDungeonStage::FindObjectByKey (0x4958800) 使用 (0x0121 << 16) | objectKey 作为 32 位哈希键，
        // 要求地面掉落 wire ObjectKey 高 16 位恒为 0（1..65534）。使用每局唯一的 SceneSlot 彻底根除碰撞与 N39->C217。
        return wire with { ObjectKey = drop.SceneSlot };
    }

    internal static LocalDungeonPickupCommand ResolvePickupCommand110(LocalDungeonState? run, LocalDungeonPickupRequest dto)
    {
        if (run is not null && dto.ObjectKey is > 0 and < ushort.MaxValue)
        {
            foreach (var drop in run.GroundDrops.Values)
            {
                if (drop.SceneSlot == dto.ObjectKey)
                {
                    byte[] remappedBody = dto.CompleteBody.ToArray();
                    if (remappedBody.Length >= 4)
                        BinaryPrimitives.WriteUInt32LittleEndian(remappedBody.AsSpan(0, 4), drop.ObjectKey);
                    return new LocalDungeonPickupCommand(drop.ObjectKey, remappedBody.ToImmutableArray());
                }
            }
        }
        return new LocalDungeonPickupCommand(dto.ObjectKey, dto.CompleteBody);
    }

    internal static bool IsStaleClient110SceneSlot(LocalDungeonState? run, LocalDungeonPickupRequest dto)
        => run is { Phase: LocalDungeonPhase.Ready }
           && dto.ObjectKey is > 0 and < ushort.MaxValue
           && !run.GroundDrops.Values.Any(drop => drop.SceneSlot == dto.ObjectKey);

    private sealed class PickupHandler : IFrameHandler
    {
        private const string StalePickupReason = "Ground object already picked or absent";

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var first = Client110DungeonPackets.ReadGroundPickup(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.Session.Id);
            var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var activeRun = context.Session.Snapshot.Get<LocalDungeonState>();

            if (context.DungeonPickups is null || activeRun?.WeiyangEntry is not null)
            {
                if (IsStaleClient110SceneSlot(activeRun, first))
                {
                    var staleOutcome = new LocalDungeonPickupOutcome(
                        LocalDungeonPickupStatus.Rejected, account, before, activeRun!, Reason: StalePickupReason);
                    return await ProjectPickupAsync(packet, context, staleOutcome, token, before);
                }
                var effect = await context.Session.SubmitAsync(
                    ResolvePickupCommand110(activeRun, first), token);
                var outcome = effect.Outcome as LocalDungeonPickupOutcome
                    ?? throw new ProtocolException("Unexpected 110CN ground pickup owner result");
                var singleResult = await ProjectPickupAsync(packet, context, outcome, token, before);
                if (outcome.Result == LocalDungeonPickupStatus.Accepted)
                    await Client110AvatarAutoPickup.SweepChainAfterManualPickupLockedAsync(context, token);
                return singleResult;
            }

            IReadOnlyList<WirePacket> packets = await context.DungeonPickups.CollectAsync();
            var dtos = packets
                .Select(frame => Client110DungeonPackets.ReadGroundPickup(frame.Body))
                .ToArray();
            var validIndices = new List<int>(dtos.Length);
            var validCommands = ImmutableArray.CreateBuilder<LocalDungeonPickupCommand>(dtos.Length);
            for (int index = 0; index < dtos.Length; index++)
            {
                if (!IsStaleClient110SceneSlot(activeRun, dtos[index]))
                {
                    validIndices.Add(index);
                    validCommands.Add(ResolvePickupCommand110(activeRun, dtos[index]));
                }
            }

            var outcomes = new LocalDungeonPickupOutcome[packets.Count];
            if (validCommands.Count > 0)
            {
                var batchEffect = await context.Session.SubmitAsync(new LocalDungeonPickupBatchCommand(validCommands.ToImmutable()), token);
                var batch = batchEffect.Outcome as LocalDungeonPickupBatchOutcome
                    ?? throw new ProtocolException("Unexpected 110CN ground pickup batch owner result");
                if (batch.Items.Length != validIndices.Count)
                    throw new ProtocolException("110CN pickup batch omitted a request result");
                for (int i = 0; i < validIndices.Count; i++)
                    outcomes[validIndices[i]] = batch.Items[i];
            }
            for (int index = 0; index < outcomes.Length; index++)
            {
                outcomes[index] ??= new LocalDungeonPickupOutcome(
                    LocalDungeonPickupStatus.Rejected, account, before, activeRun!, Reason: StalePickupReason);
            }

            RouteResult? completed = null;
            bool anyAccepted = false;
            for (int index = 0; index < packets.Count; index++)
            {
                var frame = packets[index];
                var itemOutcome = outcomes[index];
                completed = await context.DungeonPickups.ProjectAsync(
                    index,
                    itemOutcome.Assets,
                    () => ProjectPickupAsync(frame, context, itemOutcome, token, before));
                if (itemOutcome.Result == LocalDungeonPickupStatus.Accepted)
                    anyAccepted = true;
                if (itemOutcome.Result != LocalDungeonPickupStatus.Rejected && itemOutcome.Assets is { } projected)
                    before = projected;
            }
            if (anyAccepted)
                await Client110AvatarAutoPickup.SweepChainAfterManualPickupLockedAsync(context, token);
            return completed!;
        }
    }

    internal static async ValueTask<RouteResult> ProjectPickupAsync(
        WirePacket packet,
        RouteContext context,
        LocalDungeonPickupOutcome outcome,
        CancellationToken token,
        LocalAssetsSnapshot? before)
    {
        var dto = Client110DungeonPackets.ReadGroundPickup(packet.Body);
        await context.RecordResultAsync("Client110DungeonPickup" + outcome.Result, JsonSerializer.Serialize(new
        {
            outcome.Run.RunId,
            dto.ObjectKey,
            outcome.Reason,
            Template = outcome.Drop?.Reward.Template?.TemplateId ?? outcome.Drop?.Reward.Artifact?.TemplateId,
            Gold = outcome.Drop?.Reward.Gold,
            Count = outcome.Drop?.Reward.ItemCount,
            Slot = outcome.Granted?.Slot ?? outcome.SpecialGranted?.Slot
        }));

        if (outcome.Result == LocalDungeonPickupStatus.Rejected)
        {
            string reason = outcome.Reason ?? string.Empty;
            bool goldLimit = reason.Contains("gold", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("wallet", StringComparison.OrdinalIgnoreCase);
            bool categoryFull = reason == "Asset destination category is full";
            bool bagLimit = !goldLimit && !categoryFull
                && (reason.Contains("weight", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("full", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("space", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("stack", StringComparison.OrdinalIgnoreCase)
                    || reason.Contains("capacity", StringComparison.OrdinalIgnoreCase));
            // 110CN ACK 43 (0x143f4f500): error 4/22 triggers dstr[42077] "[item]数量超过stackLimit个，无法持有更多",
            // which misreports a full category as a stack limit and uses a default stack limit for gold.
            // Error 21 clears the pending pickup without a native message.
            await SendReplyAsync(context, 43, packet.Sequence, LocalDungeonDropPackets.PickupRejected(bagLimit ? (ushort)4 : (ushort)21), token);
            if (categoryFull)
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("对应物品栏已满，无法拾取。"), token);
            }
            else if (goldLimit)
            {
                long limit = outcome.Account.Selected is { } ch && outcome.Assets?.CarryLimits?.Policy is { } policy
                    ? LocalGoldExpansionRules.CarryLimit(ch, policy) : 400_000_000L;
                var state=PickupWarnings.GetValue(context.Session,static _=>new PickupWarningState());
                var key=new GoldPickupWarning(outcome.Run.RunId,outcome.Account.Selected?.Id??0,
                    outcome.Assets?.Gold??before?.Gold??0,limit);
                if(state.Gold!=key)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement($"持有金币已达当前携带上限（{FormatGoldCarryLimit(limit)}），无法拾取更多金币。"), token);
                    // Failed sends must not be mistaken for a delivered warning.
                    state.Gold=key;
                }
            }
            return new("LocalDungeonPickupRejected", outcome.Reason);
        }

        var outbound = BuildPickupNoticeFrames(context, outcome, before, includeAck43: true);

        var frames = outbound
            .Select(p => PacketCodec.EncodeGame(PacketDirection.ServerToClient, p.Class, p.Opcode, packet.Sequence, p.Body))
            .ToArray();
        foreach (var frame in frames)
            await context.SendAsync(frame, token);

        if(outcome.Result==LocalDungeonPickupStatus.Accepted&&outcome.Drop?.Reward.IsGold==true)
            PickupWarnings.GetValue(context.Session,static _=>new PickupWarningState()).Gold=null;

        return new("LocalDungeonPickup" + outcome.Result, outcome.Reason);
    }

    internal static List<(byte Class, ushort Opcode, byte[] Body)> BuildPickupNoticeFrames(
        RouteContext context,
        LocalDungeonPickupOutcome outcome,
        LocalAssetsSnapshot? before,
        bool includeAck43)
    {
        if (outcome.Assets is not { } assets || outcome.Drop is not { } drop)
            throw new ProtocolException("110CN pickup omitted its committed asset projection");

        bool ordinaryDelta = outcome.Result == LocalDungeonPickupStatus.Accepted
            && before?.BelongsTo(outcome.Account) == true
            && before.Revision <= assets.Revision
            && before.AccountRevision <= assets.AccountRevision
            && drop.Reward.Weiyang is null
            && drop.Reward.Template is { AccountCommonInventory: false } ordinary
            && ordinary.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable
            && !outcome.GrantedRows.IsDefaultOrEmpty
            && outcome.GrantedRows.All(row => row.Location == 0)
            && LocalItemRules.BagLocation(ordinary) == 0;

        var identities = outcome.GrantedRows.Select(row => row.InstanceId).ToHashSet();
        var outbound = new List<(byte Class, ushort Opcode, byte[] Body)>();
        if (includeAck43)
            outbound.Add((1, 43, LocalDungeonDropPackets.PickupAccepted()));

        if (outcome.Result == LocalDungeonPickupStatus.Accepted)
        {
            ushort destination = outcome.Granted?.Slot ?? outcome.SpecialGranted?.Slot ?? 0;
            if (outcome.Granted is { } granted
                && drop.Reward.Template is { Kind: LocalItemKind.Stackable, AccountCommonInventory: false } stackTemplate
                && granted.Slot < LocalItemRules.BagFirstSlot(stackTemplate))
            {
                destination = LocalItemRules.BagFirstSlot(stackTemplate);
            }
            byte pickerSlot = 0;
            int pickerIdx = outcome.Run.PartyCombatMembers.IsDefaultOrEmpty
                ? -1
                : outcome.Run.PartyCombatMembers.IndexOf(outcome.Account.Selected!.Id);
            if (pickerIdx >= 0 && !outcome.Run.PartyCombatSlots.IsDefaultOrEmpty
                && pickerIdx < outcome.Run.PartyCombatSlots.Length
                && outcome.Run.PartyCombatSlots[pickerIdx] < 8)
            {
                pickerSlot = outcome.Run.PartyCombatSlots[pickerIdx];
            }
            outbound.Add((0, 39, LocalDungeonDropPackets.PickupResult(
                WireDrop110(drop),
                outcome.Account.Selected!.Id,
                destination,
                pickerSlot)));
        }

        // Wisdom weekly stones share inventory 45 with Weiyang fragments. Replay
        // must also refresh an empty inventory after the original grant was spent.
        if (drop.Reward.Template is { AccountCommonInventory: true })
        {
            outbound.Add((0, 13, Client110FestivalItemsModule.CommonInventoryPacket188(assets)));
            return outbound;
        }

        bool isWeiyangDrop = drop.Reward.Weiyang is not null
            || drop.Reward.Template is { Kind: LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass };

        if (ordinaryDelta)
        {
            foreach (var deltaBody in BuildBagDeltaN14(before!, assets, refreshWallets: false))
                outbound.Add((0, 14, deltaBody));
        }
        else if (!isWeiyangDrop)
        {
            var updates = LocalItemRules.All(assets)
                .Where(row => row.Location == 0 && identities.Contains(row.InstanceId))
                .OrderBy(row => row.Slot)
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            outbound.Add((0, 14, BuildBagUpdateN14(drop.Reward.IsGold ? checked((uint)assets.Gold) : null, updates)));
        }

        if (drop.Reward.Template is { Kind: LocalItemKind.WeiyangOdd or LocalItemKind.WeiyangCompass } weiyangItem)
        {
            byte location = LocalWeiyangAssetRules.Inventory(weiyangItem);
            bool isOdd = weiyangItem.Kind == LocalItemKind.WeiyangOdd;
            var changed = outcome.Result == LocalDungeonPickupStatus.Accepted
                ? assets.Items
                    .Where(row => row.Location == location
                        && row.Template == weiyangItem
                        && identities.Contains(row.InstanceId)
                        && LocalWeiyangGroundRewards.GrantDestination(weiyangItem, location, row.Slot))
                    .OrderBy(row => row.Slot)
                    .ToArray()
                : [];
            if (changed.Length > 0 && changed.Length == outcome.GrantedRows.Length)
            {
                var rows = changed
                    .Select(row => isOdd ? LocalWeiyangProjection.OddRow(row) : LocalWeiyangProjection.CompassRow(row))
                    .ToArray();
                outbound.Add((0, 14, Client110WeiyangPackets.ItemRows(location, rows)));
            }
            else
            {
                outbound.Add((0, 13, isOdd
                    ? Client110AssetsSkillsModule.WeiyangOddBagPacket110(assets)
                    : Client110AssetsSkillsModule.WeiyangCompassBagPacket110(assets)));
                if (isOdd && LocalWeiyangProjection.HasWorn(assets))
                {
                    var selected = outcome.Account.Selected!;
                    outbound.Add((0, 2, LocalActorProjection.Mode1(
                        context, LocalEntryModule.View(selected), true, assets)));
                    foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(selected, assets))
                        outbound.Add((0, wornOpcode, wornBody));
                }
            }
        }

        if (!ordinaryDelta && !isWeiyangDrop && (outcome.Result != LocalDungeonPickupStatus.Accepted || !drop.Reward.IsGold))
            outbound.Add((0, 13, BuildBagN13(assets)));

        return outbound;
    }

    // -------------------------------------------------------------------------
    // 4. Player Death, Coin Revival & Dungeon/Selector Return (C40/C41/C42/C132)
    // -------------------------------------------------------------------------

    private sealed class RevivalHandler(ILocalTownRoutes? towns = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            SessionCommand command;
            bool releaseGiveUpLock = false;
            switch (packet.Opcode)
            {
                case 40:
                    var (x, y, related) = Client110DungeonPackets.ReadPlayerDeath(packet.Body);
                    if (context.NativeRequestIsNew == false)
                        return new("LocalRevivalReplay");
                    command = new LocalPlayerDeathCommand(x, y, related);
                    break;
                case 41:
                    bool allowExpiredWindow = context.Session.Snapshot.Get<LocalDungeonState>() is { Definition.Id: var reviveDgnId } reviveRun
                        && (reviveDgnId is >= Client110BakalRaidModule.FirstDungeonId and <= Client110BakalRaidModule.LastDungeonId
                            || reviveDgnId == 100003219 && reviveRun.RunId == context.PreBakalLivePeerRevivalRun);
                    command = new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body))
                    {
                        AllowExpiredWindow = allowExpiredWindow
                    };
                    break;
                case 42:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);
                    // ESC can still arrive from the cleared room after C72 has retired its run.
                    if (LocalWeiyangEntryScene.ReservedExit(context.Session.Snapshot) is not null)
                    {
                        command = new LocalDungeonSelectionReturnCommand();
                        break;
                    }
                    if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading })
                        await context.Session.SubmitAsync(new LocalDungeonLoadedCommand { NativeRequestIsNew = context.NativeRequestIsNew }, token);
                    releaseGiveUpLock = context.Session.Snapshot.Get<LocalDungeonState>() is
                        { Phase: LocalDungeonPhase.Ready or LocalDungeonPhase.Loading, DungeonCleared: false, RunId: var giveUpRun }
                        && giveUpRun != Guid.Empty;
                    command = new LocalDungeonReturnCommand();
                    break;
                case 132:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);
                    command = new LocalDungeonSelectionReturnCommand();
                    break;
                default:
                    throw new ProtocolException($"Unsupported 110CN revival opcode: {packet.Opcode}");
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalRevivalOutcome
                ?? throw new ProtocolException("110CN revival owner returned an unexpected result");
            await ProjectRevivalAsync(outcome, context, packet.Sequence, packet.Opcode, token, beforeAssets, towns);
            if (releaseGiveUpLock && outcome.Result == LocalRevivalStatus.Returned)
                await SendReplyAsync(context, 42, packet.Sequence, LocalRevivalPackets.GiveUpPenaltyApplied(), token);
            if (packet.Opcode == 42 && outcome.Result == LocalRevivalStatus.Returned)
                await ProjectSpecialRewards110Async(context, packet.Sequence, token);
            return new("LocalRevival" + outcome.Result, outcome.Reason);
        }
    }

    internal static async ValueTask ProjectRevivalAsync(
        LocalRevivalOutcome outcome,
        RouteContext context,
        ushort sequence,
        ushort opcode,
        CancellationToken token,
        LocalAssetsSnapshot? beforeAssets = null,
        ILocalTownRoutes? towns = null)
    {
        await context.RecordResultAsync("Client110Revival" + outcome.Result,
            $"run={outcome.Run.RunId}; cycle={outcome.Run.DeathCycle}; reason={outcome.Reason}");

        if (outcome.Result == LocalRevivalStatus.Rejected)
        {
            if (opcode == 41)
            {
                await SendReplyAsync(context, 41, sequence, Client110DungeonPackets.ReviveRejected(), token);
                return;
            }
            if (opcode is 40 or 42 or 132)
                return;
            throw new ProtocolException(outcome.Reason ?? "110CN dungeon revival action rejected");
        }

        if (outcome.Result == LocalRevivalStatus.Ignored)
            return;

        if (outcome.Result == LocalRevivalStatus.Replay && opcode == 41)
        {
            await SendReplyAsync(context, 41, sequence, Client110DungeonPackets.ReviveRejected(), token);
            return;
        }

        var character = outcome.Account.Selected ?? throw new ProtocolException("110CN revival outcome has no character");
        switch (outcome.Result)
        {
            case LocalRevivalStatus.Dead:
                await SendNoticeAsync(context, 32, sequence, LocalRevivalPackets.State(character.Id, alive: false), token);
                if (LocalRevivalModule.FormatDeathAllowance(outcome) is { } deathAllowance)
                    await SendNoticeAsync(context, LocalChatPackets.PrivateOpcode, sequence, LocalChatPackets.Private(1, 0, "[系统]", deathAllowance), token);
                break;

            case LocalRevivalStatus.Revived:
                if (opcode == 41)
                {
                    ushort ackTarget = outcome.SponsorTargetActor != 0 ? outcome.SponsorTargetActor : character.Id;
                    await SendReplyAsync(context, 41, sequence, Client110DungeonPackets.ReviveAccepted(ackTarget), token);
                }
                if (outcome.SponsorTargetActor == 0)
                {
                    byte[] stateBody = outcome.BlessedRevival
                        ? LocalRevivalPackets.BlessingRevived(character.Id)
                        : LocalRevivalPackets.State(character.Id, alive: true);
                    await SendNoticeAsync(context, 32, sequence, stateBody, token);
                }
                if (outcome.Assets is { } revivedAssets)
                {
                    await SendNoticeAsync(context, 14, sequence,
                        Client110DungeonPackets.ReviveCoinUpdate(checked((uint)revivedAssets.Coin)), token);
                }
                if (outcome.Oculus is { } revivedOculus)
                    await SendNoticeAsync(context, 1771, sequence, LocalOculusModule.RunningState(revivedOculus), token);
                break;

            case LocalRevivalStatus.Returned:
                if (outcome.AbandonedHopeMission != 0)
                    await SendReplyAsync(context, 32, sequence, LocalQuestsPackets.Abandoned(outcome.AbandonedHopeMission), token);
                if (opcode == 41)
                    await SendReplyAsync(context, 41, sequence, Client110DungeonPackets.ReviveRejected(), token);

                var actor = ResolveReturnedActor(character, context, opcode, towns);
                await SendNoticeAsync(context, 23, sequence, Client110EntryPackets.Area(actor), token);
                await SendNoticeAsync(context, 24, sequence, Client110EntryPackets.Town(actor), token);
                if (outcome.Assets is { } returnedAssets)
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                        context, sequence, beforeAssets ?? outcome.BeforeAssets, returnedAssets, token);
                break;
        }
    }

    private static LocalCharacterView ResolveReturnedActor(
        LocalCharacter character,
        RouteContext context,
        ushort opcode = 0,
        ILocalTownRoutes? towns = null)
    {
        var actor = LocalEntryModule.View(character);
        if (context.Session.Snapshot.Get<LocalChannelState>() is { Position: { } point } channel
            && (channel.Kind == LocalChannelKind.Oculus
                || (channel.Kind == LocalChannelKind.SpecialLobby
                    && (channel.SpecialChannelId is 69 or 72 or 73
                        || LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId)))))
        {
            actor = actor with
            {
                Town = checked((byte)point.Town),
                Area = checked((byte)point.Area),
                X = point.X,
                Y = point.Y,
                Direction = point.Direction,
                AreaState = 0
            };
        }
        else if (opcode == 132 && towns is not null)
        {
            // 110CN 选图取消(C132)回普通城镇时，若下发门外陈旧坐标（走步期间 SkipTransientPersistence 未落盘），
            // 客户端 N24 (0x3ffd900 -> 0x58b3170) 会将防重入守卫 [CNTown+0x338] 置为 NULL，
            // 首帧残留移动状态将角色推入副本门后立即命中 0x58a7f8e 二次触发 C15 重开选图界面。
            // 将 N23/N24 落点锚定至副本门(-1/-1)与可行走区交集内，使 0x58b3170 正确初始化防重入守卫。
            var reference = character;
            if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } account
                && context.Session.Snapshot.Get<LocalTownLivePosition>() is { } livePos
                && livePos.Matches(account, character))
            {
                reference = character with { X = livePos.X, Y = livePos.Y };
            }
            if (towns.DungeonGateReturnPoint(reference) is { } gatePoint)
            {
                actor = actor with
                {
                    X = gatePoint.X,
                    Y = gatePoint.Y
                };
            }
        }
        return actor;
    }


    // -------------------------------------------------------------------------
    // 11. In-Dungeon Skill/Object Action Sync (C38 11B, no ACK, silent observe)
    // -------------------------------------------------------------------------

    private sealed class SilentCombatActionHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            bool native11B = packet.Body.Length is 11 or 15 || (packet.Body.Length == 12 && packet.Body[11] == 0);
            await context.RecordResultAsync("Client110DungeonC38Observed", JsonSerializer.Serialize(new
            {
                Length = packet.Body.Length,
                Native11B = native11B
            }));
            return new("Client110DungeonC38Observed", $"len={packet.Body.Length}");
        }
    }

    private static string FormatGoldCarryLimit(long limit)
    {
        if (limit >= 100_000_000 && limit % 100_000_000 == 0)
            return $"{limit / 100_000_000}亿";
        if (limit >= 10_000 && limit % 10_000 == 0)
            return $"{limit / 10_000}万";
        return limit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

}
