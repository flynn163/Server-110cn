using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110DungeonModule
{
    // -------------------------------------------------------------------------
    // 1. Selector / Entry / Load / Room Transition (C15 / C16 / C37 / C45)
    // -------------------------------------------------------------------------

    internal static byte[] BuildPermissionsN5(LocalCharacter character, IReadOnlyList<uint> ids)
    {
        var rows = new (uint DungeonId, sbyte Level)[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            uint id = ids[i];
            rows[i] = (id, LocalDungeonDifficultyRules.WirePermissionLevel110(character, id));
        }
        return LocalDungeonPackets.Permissions(rows);
    }

    // Verified native C16: Field7 0=normal, 1=classic hell on eligible routes.
    internal static bool ClassicHellMarker110(EnterDungeonRequest request)
        => request.Field7==1&&request.Field8==0&&request.Field5==0&&request.Flag==0
            &&LocalDungeonPackets.SupportedOptions(request with {Field7=0});

    internal static bool SupportedOptions110(EnterDungeonRequest request)
    {
        if (LocalDungeonPackets.SupportedOptions(request))
            return true;

        // 110CN 普通/英豪/高级/深渊地下城（如 Gate 324/326/327/329/352/353/354 白图英豪、
        // 均衡仲裁者 100003305、风暴逆鳞 100003295）可能携带英豪难度(5..9)及原生模式标记(Field7/8/15/Flag)；
        // 艾尔文泪湖 (100003126) 的 Field5 携带选区起始层号 (1/36/61/86, 范围 0..100)；
        // 哈林黎明裂缝 (530) 等 95 级特殊地下城在 C16 尾部 NativeExtension 携带 0xFFFFFFFF 哨兵值。
        // 实际准入仍由 LocalDungeon.cs 严格校验 run.Permissions。
        ushort maxField5 = request.Dungeon == Client110ElvenmereModule.DungeonId ? (ushort)100 : (ushort)10;
        if (request.Dungeon <= int.MaxValue
            && request.Difficulty <= 9
            && request.Field5 <= maxField5
            && request.Field7 <= 10
            && request.Field8 <= 10
            && request.Field9 is 0 or ushort.MaxValue
            && request.Field11 == 0
            && request.Field15 <= 1
            && request.Flag <= 1
            && request.NativeExtension is null or 0 or uint.MaxValue)
        {
            return true;
        }

        return false;
    }

    private sealed class AssaultModeSelectHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint baseDungeonId = Client110DungeonPackets.ReadAssaultModeSelect(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is not { Phase: LocalEntryPhase.TownReady, Selected: { } selected }
                || selected.Level < 95)
            {
                await SendReplyAsync(context, Client110DungeonPackets.AssaultModeSelectOpcode, packet.Sequence,
                    Client110DungeonPackets.AssaultModeSelectRejected(4), token);
                await context.RecordResultAsync("Client110AssaultSelectRejected",
                    JsonSerializer.Serialize(new { BaseDungeonId = baseDungeonId, Reason = "TownReady Lv95 character required" }));
                return new("Client110AssaultSelectRejected", "TownReady Lv95 character required");
            }

            var now = DateTimeOffset.UtcNow;
            var (_, weekday) = LocalHarlemHellRules.CurrentAssaultDayAndWeekday(now);
            var daily = await LocalHarlemHellRules.ReadAssaultStateAsync(
                AdvancedDungeonStore, account.Account, selected.Id, now, token);

            if (baseDungeonId == LocalHarlemHellRules.AssaultNormalBaseDungeonId
                && daily.NormalClears >= LocalHarlemHellRules.AssaultNormalDailyCap)
            {
                await SendReplyAsync(context, Client110DungeonPackets.AssaultModeSelectOpcode, packet.Sequence,
                    Client110DungeonPackets.AssaultModeSelectRejected(0xEC), token);
                await context.RecordResultAsync("Client110AssaultSelectRejected",
                    JsonSerializer.Serialize(new { Character = selected.Id, BaseDungeonId = baseDungeonId, daily.NormalClears, Reason = "Normal daily cap reached" }));
                return new("Client110AssaultSelectRejected", "Normal daily cap reached");
            }

            if (baseDungeonId == LocalHarlemHellRules.AssaultHiddenBaseDungeonId
                && daily.HiddenClears >= LocalHarlemHellRules.AssaultHiddenDailyCap)
            {
                await SendReplyAsync(context, Client110DungeonPackets.AssaultModeSelectOpcode, packet.Sequence,
                    Client110DungeonPackets.AssaultModeSelectRejected(0xEC), token);
                await context.RecordResultAsync("Client110AssaultSelectRejected",
                    JsonSerializer.Serialize(new { Character = selected.Id, BaseDungeonId = baseDungeonId, daily.HiddenClears, Reason = "Hidden daily cap reached" }));
                return new("Client110AssaultSelectRejected", "Hidden daily cap reached");
            }

            uint rollSeed = (uint)RandomNumberGenerator.GetInt32(int.MaxValue);
            uint? target = LocalHarlemHellRules.SelectAssaultTargetDungeon(baseDungeonId, weekday, rollSeed);
            if (target is null)
            {
                await SendReplyAsync(context, Client110DungeonPackets.AssaultModeSelectOpcode, packet.Sequence,
                    Client110DungeonPackets.AssaultModeSelectRejected(4), token);
                await context.RecordResultAsync("Client110AssaultSelectRejected",
                    JsonSerializer.Serialize(new { Character = selected.Id, BaseDungeonId = baseDungeonId, Reason = "Unsupported assault base dungeon" }));
                return new("Client110AssaultSelectRejected", "Unsupported assault base dungeon");
            }

            await SendReplyAsync(context, Client110DungeonPackets.AssaultModeSelectOpcode, packet.Sequence,
                Client110DungeonPackets.AssaultModeSelectAccepted(target.Value), token);
            await context.RecordResultAsync("Client110AssaultSelectAccepted",
                JsonSerializer.Serialize(new { Character = selected.Id, BaseDungeonId = baseDungeonId, TargetDungeonId = target.Value, Weekday = weekday, daily.NormalClears, daily.HiddenClears }));
            return new("Client110AssaultSelectAccepted", $"base={baseDungeonId}->target={target.Value}");
        }
    }

    private sealed class DungeonFlowHandler(ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            SessionCommand command;
            EnterDungeonRequest? enterRequest = null;
            ReadOnlyMemory<byte> moveRoomExtension = default;
            bool client110LegionFlow = context.Client110Bridge
                && (LocalSpecialChannelRules.IsClient110LegionOrPreBakal(context.ChannelId)
                    || context.ChannelId == Client110AdvancedDungeonModule.CodeNameGaeBolgChannelId);
            switch (packet.Opcode)
            {
                case 15:
                    if (await TryPrepareWeiyangSelectorAsync(packet, context, token) is { } reserved)
                        return reserved;
                    command = new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body))
                    {
                        DirectMoveReplaceActive = client110LegionFlow,
                        Client110Native = context.Client110Bridge,
                        Client110WeiyangLobby = context.Client110Bridge && context.ChannelId == 69
                            && packet.Body.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(packet.Body) == 0
                    };
                    break;
                case LocalDungeonPackets.OperationHopeSelectOpcode:
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);
                    command = new LocalOperationHopeSelectCommand();
                    break;
                case 16:
                    var enter = RequestParser.Enter(packet.Body);
                    enterRequest = enter;
                    bool mistAnomalyActive = false;
                    if (context.Client110Bridge
                        && LocalMistHellpartyRules.IsMistDungeon(enter.Dungeon)
                        && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Account: { Length: > 0 } mistAcc })
                    {
                        var nowUtc = DateTimeOffset.UtcNow;
                        var mistState = await LocalMistHellpartyRules.ReadAccountStateAsync(
                            AdvancedDungeonStore, mistAcc, nowUtc, token);
                        mistAnomalyActive = LocalMistHellpartyRules.IsActivated(
                            [mistState], LocalMistHellpartyRules.CurrentDay(nowUtc));
                    }
                    command = new LocalDungeonEnterCommand(enter.Dungeon, SupportedOptions110(enter), enter.QuestHint)
                    {
                        Difficulty = enter.Difficulty,
                        ChallengeStage = enter.Field5,
                        ClassicHellRequested = ClassicHellMarker110(enter),
                        MistAnomalyActive = mistAnomalyActive,
                        DirectMoveReplaceActive = client110LegionFlow
                    };
                    break;
                case 37:
                    LocalDungeonPackets.ReadLoaded(packet.Body);
                    command = new LocalDungeonLoadedCommand
                    {
                        NativeRequestIsNew = context.NativeRequestPosition is >= 0 ? context.NativeRequestIsNew : null
                    };
                    break;
                case 45:
                    await Client110AvatarAutoPickup.SweepBeforeRoomMoveLockedAsync(context, token);
                    var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    if (move.RoomExtension.Length == Client110DungeonPackets.RoomExtensionBytes)
                        moveRoomExtension = move.RoomExtension.AsMemory();
                    command = new LocalDungeonMoveCommand(move.X, move.Y)
                    {
                        Layer = move.Layer,
                        Sequence = packet.Sequence,
                        VillageLandingSentAt = context.Session.Snapshot.Get<LocalDungeonState>() is { Scene.MapId: 16408 } village
                            ? Client110VillageElevator.LandingSentAt(context.Session, village.RunId) : null,
                        ExtraRoomMonsters = context.Client110RoomMonsters
                    };
                    break;
                default:
                    throw new ProtocolException($"Unsupported 110CN dungeon flow opcode: {packet.Opcode}");
            }

            if (packet.Opcode is 15 or 16)
                await ProjectSpecialRewards110Async(context, packet.Sequence, token);

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalDungeonOutcome
                ?? throw new ProtocolException("Unexpected 110CN dungeon flow owner result");
            if (command is LocalDungeonMoveCommand moveRequest && outcome.Run.Definition?.Id == 53)
                await context.RecordResultAsync("Client110VillageMove", JsonSerializer.Serialize(new
                {
                    moveRequest.X, moveRequest.Y, moveRequest.Layer, outcome.Result, outcome.Reason, Map = outcome.Run.Scene?.MapId
                }));
            return await ProjectDungeonFlowAsync(packet, outcome, context, quests, token, enterRequest, moveRoomExtension);
        }
    }

    private static async ValueTask<RouteResult> ProjectDungeonFlowAsync(
        WirePacket packet,
        LocalDungeonOutcome outcome,
        RouteContext context,
        ILocalQuestCatalog? quests,
        CancellationToken token,
        EnterDungeonRequest? enterRequest = null,
        ReadOnlyMemory<byte> moveRoomExtension = default)
    {
        var selected = outcome.Account.Selected ?? throw new ProtocolException("110CN dungeon result has no character");
        var actor = LocalDungeonFlow.ActorView(selected,outcome.Result);
        var ctx110 = WithBridgeFlag(context);

        if (outcome.OperationHopeRemaining is { } hopeCounts)
        {
            await SendNoticeAsync(context, LocalEvildomWarPackets.CountersOpcode, packet.Sequence,
                LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon, hopeCounts.Daily, hopeCounts.Weekly), token);
        }

        await context.RecordResultAsync("Client110Dungeon" + outcome.Result, JsonSerializer.Serialize(new
        {
            outcome.Reason,
            outcome.Rejection,
            outcome.Run.Phase,
            outcome.Run.Gate,
            Character = selected.Id,
            Dungeon = outcome.Run.Definition?.Id,
            Map = outcome.Run.Scene?.MapId,
            outcome.Run.InCinematicLayer,
            outcome.Run.TransitionMode,
            Monsters = outcome.Run.Scene?.Monsters.Length,
            RequestedDungeon = enterRequest?.Dungeon,
            RequestedDifficulty = enterRequest?.Difficulty,
            RequestedField5 = enterRequest?.Field5,
            RequestedField7 = enterRequest?.Field7,
            RequestedField8 = enterRequest?.Field8,
            RequestedField9 = enterRequest?.Field9,
            RequestedField11 = enterRequest?.Field11,
            RequestedField15 = enterRequest?.Field15,
            RequestedFlag = enterRequest?.Flag,
            RequestedNativeExt = enterRequest?.NativeExtension,
            InPermissions = enterRequest is null ? (bool?)null : outcome.Run.Permissions.Contains(enterRequest.Dungeon)
        }));

        if (outcome.Result == LocalDungeonStatus.Rejected)
        {
            switch (packet.Opcode)
            {
                case 15:
                    await SendReplyAsync(context, 15, packet.Sequence, Client110DungeonPackets.SelectRejected(4), token);
                    if (outcome.Rejection == LocalDungeonRejection.ContentPhaseLocked && !string.IsNullOrWhiteSpace(outcome.Reason))
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement(outcome.Reason), token);
                    break;
                case 16:
                    byte[] rejectBody = outcome.Rejection switch
                    {
                        LocalDungeonRejection.FatigueUnavailable => Client110DungeonPackets.EnterFatigueRejected(),
                        LocalDungeonRejection.LevelTooLow => Client110DungeonPackets.EnterLevelRejected(),
                        _ => Client110DungeonPackets.EnterRejected(4)
                    };
                    await SendReplyAsync(context, 16, packet.Sequence, rejectBody, token);
                    if (outcome.Rejection == LocalDungeonRejection.ChallengeFameUnavailable)
                    {
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement($"名望不足，挑战模式需要名望{LocalFarmingDungeonRules.ChallengeFameRequirement}。"), token);
                    }
                    if (outcome.Rejection is LocalDungeonRejection.Client110DifficultyLocked or LocalDungeonRejection.ContentPhaseLocked
                        && !string.IsNullOrWhiteSpace(outcome.Reason))
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement(outcome.Reason), token);
                    if (outcome.Rejection == LocalDungeonRejection.Client110FameUnavailable)
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement($"名望不足，当前难度需要冒险家名望 {outcome.RequiredFame:N0}。"), token);
                    if (outcome.Rejection == LocalDungeonRejection.WisdomTicketUnavailable && outcome.RequiredEntryTickets > 0)
                    {
                        byte[] ticketNotice = !string.IsNullOrWhiteSpace(outcome.EntryCostMessage)
                            ? LocalServerNoticePackets.Announcement(outcome.EntryCostMessage)
                            : LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets);
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence, ticketNotice, token);
                    }
                    if (outcome.Rejection == LocalDungeonRejection.OperationHopeCountUnavailable && !string.IsNullOrWhiteSpace(outcome.Reason))
                    {
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement(outcome.Reason), token);
                    }
                    if (outcome.Rejection == LocalDungeonRejection.OperationHopeCountInvalid)
                    {
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("代号：希望的入场记录暂时无法校验。"), token);
                    }
                    break;
                case LocalDungeonPackets.OperationHopeSelectOpcode:
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, LocalDungeonPackets.OperationHopeSelection(false), token);
                    break;
                case 45:
                    await SendReplyAsync(context, 45, packet.Sequence, [0, 4, 0], token);
                    break;
                case 37:
                    break;
                default:
                    throw new ProtocolException("110CN dungeon loading completion rejected: " + outcome.Reason);
            }
            return new("LocalDungeonRejected", outcome.Reason);
        }

        switch (outcome.Result)
        {
            case LocalDungeonStatus.OperationHopeSelected:
                await SendReplyAsync(context, LocalDungeonPackets.OperationHopeSelectOpcode, packet.Sequence,
                    LocalDungeonPackets.OperationHopeSelection(true), token);
                break;

            case LocalDungeonStatus.SelectorAcknowledged:
                await SendReplyAsync(context, 15, packet.Sequence, Client110DungeonPackets.SelectAccepted(), token);
                if (outcome.RequiredEntryTickets > 0)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets), token);
                }
                break;

            case LocalDungeonStatus.SelectorOpened:
                if (outcome.Run.Gate == LocalRubyCurse.Gate && outcome.Assets is { } rubySelectorAssets)
                    await SendRubyProjectionAsync(rubySelectorAssets, outcome.Run, context, packet.Sequence, token);
                await SendReplyAsync(context, 15, packet.Sequence, Client110DungeonPackets.SelectAccepted(), token);
                if (outcome.Run.Gate == LocalAbaddonRules.Gate)
                    await SendAbaddonView110Async(context, packet.Sequence, token);
                await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                await SendNoticeAsync(context, 5, packet.Sequence, BuildPermissionsN5(selected, outcome.Run.Permissions), token);
                if (outcome.Run.Gate == LocalWatcherRules.Gate)
                    await SendNoticeAsync(context, LocalWatcherPackets.GaugeOpcode110, packet.Sequence, LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay)), token);
                await SendNoticeAsync(context, 27, packet.Sequence, Client110DungeonPackets.EmptyN27(), token);
                if (outcome.RequiredEntryTickets > 0)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets), token);
                }
                break;

            case LocalDungeonStatus.EntryStarted:
                if (outcome.Run.Gate == LocalRubyCurse.Gate && outcome.Assets is { } rubyEntryAssets)
                    await SendRubyProjectionAsync(rubyEntryAssets, outcome.Run, context, packet.Sequence, token);
                await SendEntryAsync(outcome, ctx110, packet.Sequence, acknowledgeEntry: true, token);
                if (outcome.Run.Definition is { MistAnomalyActive: true } mistDef
                    && LocalMistHellpartyRules.IsMistDungeon(mistDef.Id)
                    && !string.IsNullOrWhiteSpace(outcome.Account.Account))
                {
                    var afterMist = await LocalMistHellpartyRules.ConsumeAccountOnAnomalyEnterAsync(
                        AdvancedDungeonStore, outcome.Account.Account, DateTimeOffset.UtcNow, token);
                    await SendNoticeAsync(context, Client110AdvancedDungeonPackets.MistHellpartyValueNoticeOpcode, packet.Sequence,
                        Client110AdvancedDungeonPackets.N2427MistHellpartyValue(
                            checked((uint)afterMist.Gauge), afterMist.UsedRewards), token);
                }
                if (outcome.Run.StormWrathWeek != 0)
                    await ProjectStormWrathWeeklyAsync(outcome.Account, context, packet.Sequence, token);
                break;

            case LocalDungeonStatus.EntryResumed:
                await SendEntryAsync(outcome, ctx110, packet.Sequence, acknowledgeEntry: true, token);
                break;

            case LocalDungeonStatus.EntryReplay:
                await SendReplyAsync(context, 16, packet.Sequence, Client110DungeonPackets.EnterAccepted(), token);
                break;

            case LocalDungeonStatus.RoomStarted:
                await SendRoomAsync(outcome, context, packet.Sequence, token, roomExtension: moveRoomExtension);
                break;

            case LocalDungeonStatus.RoomReplay:
                await SendReplyAsync(context, 45, packet.Sequence, [1], token);
                break;

            case LocalDungeonStatus.Loaded:
                await SendReplyAsync(context, 37, packet.Sequence, [1], token);
                await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(selected), token);
                await SendNoticeAsync(context, 30, packet.Sequence, new byte[5], token);
                await SendNoticeAsync(context, 120, packet.Sequence, LocalEntryPackets.TownScene(), token);
                await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                if (outcome.Run.ReceiptOwner != Guid.Empty && outcome.Run.Scene is { } scene)
                {
                    ushort first = LocalDungeonNavigation.SceneActorBase(outcome.Run);
                    foreach (ushort dead in outcome.Run.DeadActors.Where(id => id >= first && id < first + scene.Monsters.Length).Order())
                    {
                        var roomDrops = outcome.Run.GroundDrops.Values
                            .Where(drop => drop.MonsterActor == dead && drop.RoomX == scene.X && drop.RoomY == scene.Y)
                            .OrderBy(drop => drop.SceneSlot)
                            .Select(WireDrop110)
                            .ToArray();
                        await SendNoticeAsync(context, 38, packet.Sequence,
                            Client110DungeonPackets.DropsN38(dead, roomDrops, selected.Id), token);
                        if (ClearedQuestElevator(outcome.Run, dead))
                            await SendNoticeAsync(context, Client110DungeonPackets.VillageElevatorNoticeOpcode, packet.Sequence,
                                Client110DungeonPackets.VillageElevatorN254(1), token);
                    }
                    foreach (var dead in outcome.Run.DeadPassiveObjects.Where(row => row.X == scene.X && row.Y == scene.Y).OrderBy(row => row.Code))
                    {
                        if (scene.GrandineStonePer10000 > 0 && LocalDungeonCombatRules.IsGrandineStoneCode(dead.Code))
                            continue; // N29 owns the building attachments, never duplicate them via N38.
                        var passiveDrops = outcome.Run.GroundDrops.Values
                            .Where(drop => drop.MonsterActor == dead.Code && drop.RoomX == scene.X && drop.RoomY == scene.Y)
                            .OrderBy(drop => drop.SceneSlot)
                            .Select(WireDrop110)
                            .ToArray();
                        await SendNoticeAsync(context, 38, packet.Sequence,
                            Client110DungeonPackets.DropsN38(checked((ushort)dead.Code), passiveDrops, selected.Id), token);
                    }
                }
                if (outcome.Run.Gate != LocalTutorialRules.Gate || !LocalTutorialRules.Pending(selected))
                    await SendNoticeAsync(context, 3, packet.Sequence, LocalDungeonPackets.State(actor.Id), token);
                if (outcome.Run.Visited.Count == 1 && LocalOperationHopeMission.Select(outcome.Run) is > 0 and var hopeMission)
                    await SendReplyAsync(context, 31, packet.Sequence, LocalQuestsPackets.Accepted(hopeMission, 1), token);
                if (outcome.Run.Definition?.WatcherReward?.Intruder is { } intrusion && outcome.Run.Room is { } watcherRoom)
                {
                    int index = Enumerable.Range(0, watcherRoom.Monsters.Length).FirstOrDefault(i => watcherRoom.Monsters[i].WatcherIntruder, -1);
                    if (index >= 0)
                    {
                        await SendNoticeAsync(context, LocalWatcherPackets.InvadersOpcode110, packet.Sequence,
                            LocalWatcherPackets.Invaders([new(intrusion.Code, checked((uint)(LocalDungeonNavigation.ActorBase(outcome.Run) + index)), intrusion.Kind)]), token);
                    }
                }

                var loadedRoom = outcome.Run.Room ?? outcome.Run.Definition?.Start;
                if (quests is not null
                    && outcome.Run.Phase == LocalDungeonPhase.Ready
                    && loadedRoom is not null
                    && loadedRoom.Monsters.All(m => !m.BlocksRoom)
                    && outcome.Run.ClearedRooms.Contains((loadedRoom.X, loadedRoom.Y))
                    && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } loadedAssets)
                {
                    await SendNoticeAsync(context, Client110QuestPackets.ActiveQuestsOpcode, packet.Sequence,
                        BuildActiveQuestsN561(selected, loadedAssets, quests, inDungeon: true), token);
                }
                await TryWeiyangSettlementAfterLoadAsync(outcome, context, packet.Sequence, token);
                await TryScriptedSettlementAsync(context, packet.Sequence, quests, token);
                await TryForgottenForestSettlementAsync(context, packet.Sequence, token);
                if (quests is not null)
                    await TryCinematicMovieSettlementAsync(context, packet.Sequence, quests, token, questCallback: false);
                if (context.Session.Snapshot.Get<LocalDungeonState>()?.DungeonCleared == true)
                    await ProjectSpecialRewards110Async(context, packet.Sequence, token, afterRoomLoad: true);
                break;

            case LocalDungeonStatus.LoadReplay:
                await SendReplyAsync(context, 37, packet.Sequence, [1], token);
                // 巴卡尔攻坚战 / 军团本 / 机械崛起：开战双保险：若客户端真实 C37 落入 LoadReplay（例如被先到包/队友镜像提前推进 Ready），
                // 必须补发 5B N30 清零全局切房黑屏锁 byte[0x14b4d0ec1]，避免二阶段转场/多人切房永久黑屏或锁门。
                if (outcome.Run.Definition?.Id is (>= 100003149u and <= 100003165u)
                    or 100003219u
                    or 100002985u or 100002986u or 100002987u or 100002988u or 100003223u
                    or 100003180u or 100003185u or 100003190u or 100003195u or 100003200u or 100003213u
                    or 100003431u or 100003432u or 100003433u or 100003434u)
                {
                    await SendNoticeAsync(context, 30, packet.Sequence, new byte[5], token);
                }
                await TryWeiyangSettlementAfterLoadAsync(outcome, context, packet.Sequence, token);
                break;

            case LocalDungeonStatus.Sync:
                await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110EntryPackets.SyncAccepted(), token);
                break;

            case LocalDungeonStatus.LayerDeferred:
            case LocalDungeonStatus.LayerSkipped:
                break;
        }

        return new("LocalDungeon" + outcome.Result);
    }

    /// <summary>
    /// Re-enters a recovered checkpointed solo dungeon using strictly native 110CN frames
    /// (44B N27, 41B N28, 110CN N29 with 18B extension &amp; 22B spawn rows, 188B N14(list=3) worn sync,
    /// 11B N36; followed by 200B/item N38 ground-drop recovery on C37).
    /// </summary>
    public static async ValueTask SendRecoveredEntryAsync(
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(context);
        if (outcome.Result != LocalDungeonStatus.EntryResumed
            || outcome.Run.ReceiptOwner == Guid.Empty
            || !outcome.Run.Current(outcome.Account))
        {
            throw new ProtocolException("110CN ordinary recovery requires its current committed checkpoint");
        }

        var ctx110 = WithBridgeFlag(context);
        await SendNoticeAsync(ctx110, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
        await SendEntryAsync(outcome, ctx110, sequence, acknowledgeEntry: false, token);
    }

    internal static ValueTask SendEntryCoreAsync(
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        bool acknowledgeEntry,
        CancellationToken token,
        byte? recipientSlot = null,
        ReadOnlyMemory<byte> roomExtension = default,
        ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit)
        => SendEntryAsync(outcome, context, sequence, acknowledgeEntry, token, recipientSlot, roomExtension, consumableLimit);

    internal static async ValueTask SendEntryAsync(
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        bool acknowledgeEntry,
        CancellationToken token,
        byte? recipientSlot = null,
        ReadOnlyMemory<byte> roomExtension = default,
        ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit)
    {
        var selected = outcome.Account.Selected ?? throw new ProtocolException("110CN dungeon entry has no committed character");
        var actor = LocalEntryModule.View(selected);
        var definition = outcome.Run.Definition ?? throw new ProtocolException("110CN dungeon entry has no committed definition");
        bool arbitratorPity = LocalArbitratorGaugeRules.IsFull(selected.Gameplay);
        var wireRun = BuildEntryWireRun(outcome.Run, selected);

        if (definition.OperationHopeQuota is { } quota)
        {
            var hopeCounts = LocalOperationHopeAdmission.Remaining(selected.Gameplay, quota, DateTimeOffset.UtcNow);
            await SendNoticeAsync(context, LocalEvildomWarPackets.CountersOpcode, sequence,
                LocalEvildomWarPackets.Counters(definition.Id, hopeCounts.Daily, hopeCounts.Weekly), token);
        }

        if (acknowledgeEntry)
            await SendReplyAsync(context, 16, sequence, Client110DungeonPackets.EnterAccepted(), token);
        if (outcome.Result == LocalDungeonStatus.EntryStarted
            && outcome.Run.Gate == LocalTutorialRules.Gate
            && LocalTutorialRules.Pending(selected))
        {
            await SendNoticeAsync(context, 27, sequence, Client110DungeonPackets.EmptyN27(), token);
        }
        if ((definition.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide || definition.RunEntryCost is not null) && outcome.Assets is { } entryAssets)
        {
            await SendNoticeAsync(context, 13, sequence, BuildBagN13(entryAssets), token);
        }
        if (LocalWatcherRules.Supported(definition.Id))
            await SendNoticeAsync(context, LocalWatcherPackets.GaugeOpcode110, sequence, LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay)), token);
        if (definition.Abaddon)
            await SendAbaddonView110Async(context, sequence, token);

        await SendNoticeAsync(context, 5, sequence, BuildPermissionsN5(selected, [definition.Id]), token);
        await SendNoticeAsync(context, 2, sequence, LocalActorProjection.Mode0(context, actor), token);
        await SendNoticeAsync(context, 2, sequence, LocalActorProjection.Mode1(context, actor), token);
        // P0-1: Native 110CN N2 Mode1 clears & destroys all 38 worn slots and resets rune/talisman bindings.
        // Immediately restore all committed ordinary + special worn slots (avatar/pet/artifact/rune) before N28/N29.
        var wornAssets = ResolveEntryAssets(outcome, context);
        await Client110AssetsSkillsModule.ProjectAllWorn188Async(
            context, sequence, selected, wornAssets, token);
        await LocalBuffRegistrationModule.RestoreEntry110Async(context, sequence, outcome.Account, wornAssets, token);
        await Client110GuildHallModule.ProjectDungeonGuildBuffsAsync(context, selected, sequence, token);
        if (definition.Tournament is not null)
        {
            await SendNoticeAsync(context, 372, sequence, LocalTournamentModule.Information(outcome.Run), token);
            await SendNoticeAsync(context, 373, sequence, LocalTournamentPackets.Map(definition.Tournament.ArenaMapId, outcome.Run.Seed), token);
        }
        else
        {
            await SendNoticeAsync(context, 28, sequence, Client110DungeonPackets.DungeonStateN28(wireRun, consumableLimit), token);
            await SendNoticeAsync(
                context,
                Client110DungeonPackets.ConsumableUseLimitNoticeOpcode,
                sequence,
                Client110DungeonPackets.ConsumableUseLimitN1584(consumableLimit),
                token);
            if (definition.Id == LocalWisdomRules.Dungeon)
                await SendNoticeAsync(context, 1774, sequence, LocalDungeonPackets.WisdomPreparedDrop(WisdomHellType(definition)), token);
            else if (definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId)
                await SendNoticeAsync(context, 1774, sequence, LocalDungeonPackets.WisdomPreparedDrop(ArbitratorHellGrade(outcome.Run.Seed, arbitratorPity)), token);
            bool unknownForest = wireRun.Dungeon is 100003392u or 100003393u;
            byte[] n29Body = recipientSlot is { } slot && slot <= (unknownForest ? 5 : 3)
                ? Client110DungeonPackets.RoomStateSharedN29(wireRun, slot, roomExtension.Span, unknownForest)
                : Client110DungeonPackets.RoomStateN29(wireRun, roomExtension.Span);
            await SendNoticeAsync(context, 29, sequence, n29Body, token);
            if (definition.SuddenMission is { } suddenMission)
            {
                await SendNoticeAsync(
                    context,
                    Client110DungeonPackets.SuddenDungeonMissionAppearOpcode,
                    sequence,
                    Client110DungeonPackets.SuddenDungeonMissionAppearN2174(
                        suddenMission.MissionIndex,
                        suddenMission.PortalX,
                        suddenMission.PortalY),
                    token);
            }
        }
        await SendNoticeAsync(context, 36, sequence, Client110EntryPackets.Fatigue(actor), token);
        await SendNoticeAsync(context, 120, sequence, LocalEntryPackets.TownScene(), token);
    }

    internal static async ValueTask SendRoomAsync(
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        byte? recipientSlot = null,
        ReadOnlyMemory<byte> roomExtension = default,
        bool? createRoomOverride = null,
        bool acknowledgeMove = true)
    {
        var selected = outcome.Account.Selected ?? throw new ProtocolException("110CN room transition has no committed character");
        var actor = LocalEntryModule.View(selected);
        var definition = outcome.Run.Definition ?? throw new ProtocolException("110CN room transition has no committed definition");
        var wireRun = BuildRoomWireRun(outcome.Run, createRoomOverride);

        if (acknowledgeMove)
            await SendReplyAsync(context, 45, sequence, [1], token);
        if (definition.Id == LocalWisdomRules.Dungeon && wireRun.CreateRoom)
            await SendNoticeAsync(context, 1774, sequence, LocalDungeonPackets.WisdomPreparedDrop(WisdomHellType(definition)), token);
        else if (definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId && wireRun.CreateRoom)
            await SendNoticeAsync(context, 1774, sequence, LocalDungeonPackets.WisdomPreparedDrop(ArbitratorHellGrade(outcome.Run.Seed, LocalArbitratorGaugeRules.IsFull(selected.Gameplay))), token);
        bool unknownForest = wireRun.Dungeon is 100003392u or 100003393u;
        byte[] n29Body = recipientSlot is { } slot && slot <= (unknownForest ? 5 : 3)
            ? Client110DungeonPackets.RoomStateSharedN29(wireRun, slot, roomExtension.Span, unknownForest)
            : Client110DungeonPackets.RoomStateN29(wireRun, roomExtension.Span);
        await SendNoticeAsync(context, 29, sequence, n29Body, token);
        await SendNoticeAsync(context, 36, sequence, Client110EntryPackets.Fatigue(actor), token);
    }

    private static async ValueTask SendRubyProjectionAsync(
        LocalAssetsSnapshot assets,
        LocalDungeonState run,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        foreach (var projection in LocalRubyProjection.Packets(assets, run))
            await SendNoticeAsync(context, projection.Opcode, sequence, projection.Body, token);
    }

}
