using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110GrowthSupportSupport(Client110GrowthSupportCatalogData Catalog)
{
    public static Client110GrowthSupportSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110GrowthSupportCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException)
        {
            return new(Client110GrowthSupportCatalogData.Empty);
        }
        catch (InvalidDataException)
        {
            return new(Client110GrowthSupportCatalogData.Empty);
        }
    }
}

/// <summary>
/// 110CN 《利剑出鞘！成长支援活动》三联子系统 Host 协调模块：
/// - Event 368 (LevelupAndSpecEvent): N1588 / N1589 + C680 / C681
/// - Event 851 (SongOfBladeSpecEvent): N2100(subType=3 & 0) + C680 / C681 + 副本/装备养成/每日任务自动推进
/// - Event 518 (NewRoadmapEvent): N2214(256B) + C680(518, nodeIndex, coinInventorySlot)
/// 严格遵循非对称 ACK 红线：ACK680 成功 45B / 失败 7B；ACK681 成功 45B / 失败 47B。
/// </summary>
public static class Client110GrowthSupportModule
{
    private sealed class SessionOnlineTracker
    {
        public Guid OwnerGuid;
        public long Epoch;
        public ushort CharacterId;
        public DateTimeOffset LastFlushUtc;
        public bool Initialized;
    }

    private static readonly ConditionalWeakTable<GameSession, SessionOnlineTracker> OnlineTrackers = new();

    public static IFrameHandler WrapDeparture(
        IFrameHandler inner,
        Func<DateTimeOffset> clock)
        => new DepartureFlushHandler(inner, clock);

    public static IFrameHandler WrapDungeonClear(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock)
        => new Client110DungeonClearHandler(inner, (context, sequence, run, committed, token) =>
            ProjectClearAsync(context, sequence, run, committed, catalog, festival, clock, token));

    public static IFrameHandler WrapGameplayAction(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock)
        => new GameplayActionProgressHandler(inner, catalog, festival, clock);

    public static IFrameHandler WrapLevelUp(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock)
        => new LevelUpRewardHandler(inner, catalog, festival, clock);

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> LevelRewardRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> routes,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock)
    {
        foreach (var route in routes)
        {
            yield return route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 }
                ? new(route.Key, LocalItemActionModule.Wrap(route.Value,
                    inner => new LevelUpRewardHandler(inner, catalog, festival, clock)))
                : route;
        }
    }

    public static IFrameHandler WrapRosterSync(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock)
        => new RosterSyncHandler(inner, catalog, festival, battlePass, clock);

    internal static async ValueTask ProjectRosterAsync(
        RouteContext context,
        ushort sequence,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var frames = await BuildRosterFramesAsync(context, sequence, catalog, festival, battlePass, clock, token);
        if (frames.Count > 0)
            await Client110FestivalItemsModule.SendAllAsync(context, sequence, frames, token);
    }

    internal static async ValueTask<List<(byte Class, ushort Opcode, byte[] Body)>> BuildRosterFramesAsync(
        RouteContext context,
        ushort sequence,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(3);
        if (!context.Client110Bridge)
            return frames;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || account.Selected is not null || !LocalEntryRules.Owns(account, context.Session.Id))
            return frames;

        var now = clock();
        uint? battlePassEndsAt = Client110FestivalItemsModule.ResolveActiveBattlePassEndsAt(battlePass, now);
        var activeIds = festival.GetActiveEventIds();
        var endgameEvents = Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds;
        var combinedEventIds = new List<ushort>(activeIds.Length + endgameEvents.Length + 2);
        var seenEventIds = new HashSet<ushort>();
        for (int i = 0; i < activeIds.Length; i++)
            if (LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, activeIds[i]) && seenEventIds.Add(activeIds[i]))
                combinedEventIds.Add(activeIds[i]);
        foreach (ushort endgameEventId in endgameEvents)
            if (LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, endgameEventId) && seenEventIds.Add(endgameEventId))
                combinedEventIds.Add(endgameEventId);
        if (battlePassEndsAt is > 0 && LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, Client110FestivalItemsPackets.BattlePassEventId))
        {
            if (seenEventIds.Add(Client110FestivalItemsPackets.BattlePassEventId))
                combinedEventIds.Add(Client110FestivalItemsPackets.BattlePassEventId);
            if (LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, Client110AttendanceEventPackets.BattlePassCalendarEventId)
                && seenEventIds.Add(Client110AttendanceEventPackets.BattlePassCalendarEventId))
                combinedEventIds.Add(Client110AttendanceEventPackets.BattlePassCalendarEventId);
        }

        if (combinedEventIds.Count > 0)
        {
            frames.Add((0, Client110FestivalItemsPackets.EventVisibilityOpcode,
                Client110FestivalItemsPackets.EventVisibility108(
                    Client110FateTown.OpenEventIds(combinedEventIds, context.Client110Fate),
                    battlePassEndsAt,
                    dailyAttendanceDoubleDaysMmdd: Client110FestivalItemsPackets.UpcomingSundayMmdd(now))));
        }

        bool active368 = activeIds.Contains(Client110GrowthSupportPackets.LevelupEventId) && catalog.Levelup368 is not null;
        bool active851 = activeIds.Contains(Client110GrowthSupportPackets.SongOfBladeEventId) && catalog.SongOfBlade851 is not null;
        if (active368 || active851)
        {
            Client110GrowthSupportState state = Client110GrowthSupportState.Empty;
            try
            {
                var effect = await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(sequence, Client110GrowthSupportOperation.Sync),
                    token);
                if (effect.Outcome is Client110GrowthSupportOutcome outcome)
                    state = outcome.State;
            }
            catch (NotSupportedException) { }

            if (active368)
            {
                frames.Add((0, Client110GrowthSupportPackets.LevelupCharacterNoticeOpcode,
                    Client110GrowthSupportPackets.LevelupCharacterNotice1588(
                        ToLevelupCharacter1588(state, account))));
            }
            if (active851)
            {
                frames.Add((0, Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
                    Client110GrowthSupportPackets.SongOfBladeCharactersNotice2100(
                        ToSongOfBladeCharacters2100(state, account))));
            }
        }

        return frames;
    }

    internal static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        if (!context.Client110Bridge)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var activeIds = festival.GetActiveEventIds();
        bool active368 = activeIds.Contains(Client110GrowthSupportPackets.LevelupEventId) && catalog.Levelup368 is not null;
        bool active851 = activeIds.Contains(Client110GrowthSupportPackets.SongOfBladeEventId) && catalog.SongOfBlade851 is not null;
        bool active619 = activeIds.Contains(Client110GrowthSupportPackets.NewRoadmapEventId) && catalog.Roadmap619 is not null;
        if (!active368 && !active851 && !active619)
            return;

        var now = clock();
        int addSec = ConsumeOnlineSeconds(context.Session, account, character, now);
        uint fame = ResolveFame(context.Session, account, character);

        Client110GrowthSupportState state;
        Client110GrowthSupportOutcome? syncOutcome = null;
        try
        {
            var effect = await context.Session.SubmitAsync(
                new Client110GrowthSupportCommand(
                    sequence,
                    Client110GrowthSupportOperation.Sync,
                    AddOnlineSeconds: addSec,
                    CurrentFame: fame,
                    AutoClaimFirstLogin368: active368),
                token);
            if (effect.Outcome is Client110GrowthSupportOutcome outcome)
            {
                syncOutcome = outcome;
                state = outcome.State;
            }
            else
            {
                state = Client110GrowthSupportRules.NormalizeForCharacter(null, character, catalog, now, fame, addSec);
            }
        }
        catch (NotSupportedException)
        {
            state = Client110GrowthSupportRules.NormalizeForCharacter(null, character, catalog, now, fame, addSec);
        }

        bool justAutoClaimedFirstLogin = syncOutcome is { Accepted: true, AckValue0: 1 };
        var latestAcc = syncOutcome?.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>() ?? account;
        var latestChar = latestAcc.Selected ?? character;

        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(8);
        if (syncOutcome is { Accepted: true, AssetsChanged: true, Before: { } before, Assets: { } assets })
            AddInventoryDeltas(frames, before, assets);
        if (active368)
            AddLevelup368Notices(frames, state, catalog.Levelup368, latestAcc, latestChar, showFirstLoginPopupOnce: justAutoClaimedFirstLogin);
        if (active851)
            AddSongOfBlade851Notices(frames, state, catalog.SongOfBlade851, latestAcc, latestChar);
        if (active619)
            AddRoadmap619Notice(frames, state);

        if (frames.Count > 0)
            await Client110FestivalItemsModule.SendAllAsync(context, sequence, frames, token);
        if (syncOutcome is { Accepted: true, MailDelivered: true })
            await TrySendMailAlarmAsync(context, sequence, token);
    }

    internal static bool IsGrowthSupportEventId(int eventId)
        => eventId is Client110GrowthSupportPackets.LevelupEventId
            or Client110GrowthSupportPackets.SongOfBladeEventId
            or Client110GrowthSupportPackets.NewRoadmapEventId;

    internal static async ValueTask<RouteResult> HandleEventReward680Async(
        Client110EventRewardRequest request,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var now = clock();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var activeIds = festival.GetActiveEventIds();
        if (account?.Selected is not { } character || request.EventId is < 0 or > ushort.MaxValue || !activeIds.Contains((ushort)request.EventId))
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.EventRewardOpcode, sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0), token);
            return new("Client110GrowthSupportRejected", $"Growth support event {request.EventId} is inactive");
        }

        int addSec = ConsumeOnlineSeconds(context.Session, account, character, now);
        uint fame = ResolveFame(context.Session, account, character);

        switch (request.EventId)
        {
            case Client110GrowthSupportPackets.LevelupEventId:
                if (catalog.Levelup368 is null)
                    return await Reject680Async(context, sequence, request.EventId, "Levelup 368 catalog missing", token);
                return await HandleLevelup368On680Async(request, sequence, context, catalog, addSec, fame, token);

            case Client110GrowthSupportPackets.SongOfBladeEventId:
                if (catalog.SongOfBlade851 is null)
                    return await Reject680Async(context, sequence, request.EventId, "SongOfBlade 851 catalog missing", token);
                return await ExecuteAndReply680Async(
                    new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.SongOfBlade851ClaimMission,
                        Arg0: request.Parameter0,
                        Arg1: request.Parameter1,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame),
                    request.EventId,
                    sequence,
                    context,
                    catalog,
                    "Client110SongOfBlade851",
                    token);

            case Client110GrowthSupportPackets.NewRoadmapEventId:
                if (catalog.Roadmap619 is null)
                    return await Reject680Async(context, sequence, request.EventId, "Roadmap 518 catalog missing", token);
                // 实证 110CN DNF.exe 0x140f3f920..0x140f3f9a1：
                // 客户端购买路线图节点直接发送 C680(EventId=518/0x206, Parameter0=nodeIndex, Parameter1=coinInventorySlot)。
                return await ExecuteAndReply680Async(
                    new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.Roadmap619Buy,
                        Arg0: request.Parameter0,
                        Arg1: request.Parameter1,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame),
                    request.EventId,
                    sequence,
                    context,
                    catalog,
                    "Client110Roadmap518",
                    token);

            default:
                return await Reject680Async(context, sequence, request.EventId, $"Unsupported growth event {request.EventId}", token);
        }
    }

    internal static async ValueTask<RouteResult> HandleEventSpecialReward681Async(
        Client110EventSpecialReward681Request request,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var now = clock();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var activeIds = festival.GetActiveEventIds();
        if (account is null
            || !LocalEntryRules.Owns(account, context.Session.Id)
            || request.EventId is < 0 or > ushort.MaxValue
            || !activeIds.Contains((ushort)request.EventId))
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.EventSpecialRewardOpcode, sequence,
                Client110AttendanceEventPackets.EventSpecialReward681Rejected47(request.EventId), token);
            return new("Client110GrowthSupportRejected", $"Growth support event {request.EventId} is inactive");
        }

        var character = account.Selected;
        bool allowAccountLevel = (request.EventId == Client110GrowthSupportPackets.SongOfBladeEventId && request.Param0 == 1)
            || (request.EventId == Client110GrowthSupportPackets.LevelupEventId && request.Param0 == 1);
        if (character is null && !allowAccountLevel)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.EventSpecialRewardOpcode, sequence,
                Client110AttendanceEventPackets.EventSpecialReward681Rejected47(request.EventId), token);
            return new("Client110GrowthSupportRejected", $"Growth support event {request.EventId} requires selected character");
        }

        int addSec = character is not null ? ConsumeOnlineSeconds(context.Session, account, character, now) : 0;
        uint fame = character is not null ? ResolveFame(context.Session, account, character) : 0u;

        switch (request.EventId)
        {
            case Client110GrowthSupportPackets.LevelupEventId:
                if (catalog.Levelup368 is null)
                    return await Reject681Async(context, sequence, request.EventId, "Levelup 368 catalog missing", token);
                return await HandleLevelup368On681Async(request, sequence, context, catalog, addSec, fame, token);

            case Client110GrowthSupportPackets.SongOfBladeEventId:
                if (catalog.SongOfBlade851 is null)
                    return await Reject681Async(context, sequence, request.EventId, "SongOfBlade 851 catalog missing", token);
                // 0x1497f50 将活动选择开关 (+0x6c1) 写入第五个 I32。不能从职业反推玩家选择。
                Client110GrowthSupportCommand cmd851 = request.Param0 switch
                {
                    1 => new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.SongOfBlade851Designate,
                        Arg0: request.Param1,
                        Arg1: request.Param3,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame),
                    0 => new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.SongOfBlade851ClientTrigger,
                        Arg0: request.Param1,
                        Arg1: request.Param2,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame),
                    _ => new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.Sync,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame)
                };
                return await ExecuteAndReply681Async(cmd851, request.EventId, sequence, context, catalog, "Client110SongOfBlade851", token);

            case Client110GrowthSupportPackets.NewRoadmapEventId:
                if (catalog.Roadmap619 is null)
                    return await Reject681Async(context, sequence, request.EventId, "Roadmap 518 catalog missing", token);
                return await ExecuteAndReply681Async(
                    new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.Sync,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame),
                    request.EventId,
                    sequence,
                    context,
                    catalog,
                    "Client110Roadmap518",
                    token);

            default:
                return await Reject681Async(context, sequence, request.EventId, $"Unsupported growth event {request.EventId}", token);
        }
    }

    private static async ValueTask<RouteResult> HandleLevelup368On680Async(
        Client110EventRewardRequest request,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        int addSec,
        uint fame,
        CancellationToken token)
    {
        if (request.Parameter0 == 1 && request.Parameter1 == 0)
        {
            // 先尝试领取首登指定礼盒；若已领或未指定，平滑退化为 Sync 同步面板（避免刷新请求误报错）
            var attempt = await SubmitAsync(context,
                new Client110GrowthSupportCommand(sequence, Client110GrowthSupportOperation.Levelup368ClaimFirstLogin,
                    AddOnlineSeconds: addSec, CurrentFame: fame),
                token);
            if (!attempt.Accepted)
            {
                attempt = await SubmitAsync(context,
                    new Client110GrowthSupportCommand(sequence, Client110GrowthSupportOperation.Sync,
                        AddOnlineSeconds: 0, CurrentFame: fame),
                    token);
            }
            return await Reply680OutcomeAsync(attempt, request.EventId, sequence, context, catalog, "Client110Levelup368", token);
        }

        int levelArg = request.Parameter0 is 2 or 3 ? request.Parameter1 : request.Parameter0;
        var cmd = new Client110GrowthSupportCommand(
            sequence,
            Client110GrowthSupportOperation.Levelup368ClaimLevel,
            Arg0: levelArg,
            AddOnlineSeconds: addSec,
            CurrentFame: fame);
        return await ExecuteAndReply680Async(cmd, request.EventId, sequence, context, catalog, "Client110Levelup368", token);
    }

    private static async ValueTask<RouteResult> HandleLevelup368On681Async(
        Client110EventSpecialReward681Request request,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        int addSec,
        uint fame,
        CancellationToken token)
    {
        Client110GrowthSupportCommand cmd = request.Param0 switch
        {
            1 => new Client110GrowthSupportCommand(
                sequence,
                Client110GrowthSupportOperation.Levelup368Designate,
                Arg0: request.Param1,
                AddOnlineSeconds: addSec,
                CurrentFame: fame),
            2 when request.Param1 == 0 => new Client110GrowthSupportCommand(
                sequence,
                Client110GrowthSupportOperation.Levelup368ClaimFirstLogin,
                AddOnlineSeconds: addSec,
                CurrentFame: fame),
            2 or 3 => new Client110GrowthSupportCommand(
                sequence,
                Client110GrowthSupportOperation.Levelup368ClaimLevel,
                Arg0: request.Param1,
                AddOnlineSeconds: addSec,
                CurrentFame: fame),
            _ => new Client110GrowthSupportCommand(
                sequence,
                Client110GrowthSupportOperation.Sync,
                AddOnlineSeconds: addSec,
                CurrentFame: fame)
        };
        return await ExecuteAndReply681Async(cmd, request.EventId, sequence, context, catalog, "Client110Levelup368", token);
    }

    private static async ValueTask<Client110GrowthSupportOutcome> SubmitAsync(
        RouteContext context,
        Client110GrowthSupportCommand command,
        CancellationToken token)
    {
        var effect = await context.Session.SubmitAsync(command, token);
        var outcome = effect.Outcome as Client110GrowthSupportOutcome
            ?? throw new ProtocolException("Growth support owner omitted its command outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("Growth support account owner is retired");
        return outcome;
    }

    private static async ValueTask<RouteResult> ExecuteAndReply680Async(
        Client110GrowthSupportCommand command,
        int eventId,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        string tagPrefix,
        CancellationToken token)
    {
        var outcome = await SubmitAsync(context, command, token);
        return await Reply680OutcomeAsync(outcome, eventId, sequence, context, catalog, tagPrefix, token);
    }

    private static async ValueTask<RouteResult> Reply680OutcomeAsync(
        Client110GrowthSupportOutcome outcome,
        int eventId,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        string tagPrefix,
        CancellationToken token)
    {
        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>(6);
        if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
            AddInventoryDeltas(bodies, before, assets);

        var latestAcc = outcome.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>();
        AddEventNotices(bodies, eventId, outcome.State, catalog, latestAcc, latestAcc?.Selected);

        // 非对称红线：ACK680 成功 45B / 失败 7B
        bodies.Add((1, Client110FestivalItemsPackets.EventRewardOpcode,
            outcome.Accepted
                ? Client110FestivalItemsPackets.EventRewardAccepted45(eventId, [outcome.AckValue0])
                : Client110FestivalItemsPackets.EventRewardRejected7(eventId, 0)));

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        if (outcome.Accepted && outcome.MailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);

        string tag = outcome.Accepted ? tagPrefix + "Accepted" : tagPrefix + "Rejected";
        await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
        {
            EventId = eventId,
            outcome.Accepted,
            outcome.Reason,
            outcome.AckValue0,
            outcome.AssetsChanged,
            outcome.MailDelivered
        }));
        return new(tag, outcome.Reason);
    }

    private static async ValueTask<RouteResult> ExecuteAndReply681Async(
        Client110GrowthSupportCommand command,
        int eventId,
        ushort sequence,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        string tagPrefix,
        CancellationToken token)
    {
        var outcome = await SubmitAsync(context, command, token);
        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>(6);
        if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
            AddInventoryDeltas(bodies, before, assets);

        var latestAcc = outcome.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>();
        AddEventNotices(bodies, eventId, outcome.State, catalog, latestAcc, latestAcc?.Selected);

        // 非对称红线：ACK681 成功 45B / 失败 47B
        bodies.Add((1, Client110AttendanceEventPackets.EventSpecialRewardOpcode,
            outcome.Accepted
                ? Client110AttendanceEventPackets.EventSpecialReward681Accepted45(eventId, [outcome.AckValue0])
                : Client110AttendanceEventPackets.EventSpecialReward681Rejected47(eventId)));

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        if (outcome.Accepted && outcome.MailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);

        string tag = outcome.Accepted ? tagPrefix + "Accepted" : tagPrefix + "Rejected";
        await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
        {
            EventId = eventId,
            outcome.Accepted,
            outcome.Reason,
            outcome.AckValue0,
            outcome.AssetsChanged,
            outcome.MailDelivered
        }));
        return new(tag, outcome.Reason);
    }

    private static async ValueTask<RouteResult> Reject680Async(
        RouteContext context,
        ushort sequence,
        int eventId,
        string reason,
        CancellationToken token)
    {
        await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.EventRewardOpcode, sequence,
            Client110FestivalItemsPackets.EventRewardRejected7(eventId, 0), token);
        return new("Client110GrowthSupportRejected", reason);
    }

    private static async ValueTask<RouteResult> Reject681Async(
        RouteContext context,
        ushort sequence,
        int eventId,
        string reason,
        CancellationToken token)
    {
        await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.EventSpecialRewardOpcode, sequence,
            Client110AttendanceEventPackets.EventSpecialReward681Rejected47(eventId), token);
        return new("Client110GrowthSupportRejected", reason);
    }

    private static void AddEventNotices(
        List<(byte Class, ushort Opcode, byte[] Body)> frames,
        int eventId,
        Client110GrowthSupportState state,
        Client110GrowthSupportCatalogData catalog,
        LocalAccountSnapshot? account,
        LocalCharacter? character)
    {
        switch (eventId)
        {
            case Client110GrowthSupportPackets.LevelupEventId:
                AddLevelup368Notices(frames, state, catalog.Levelup368, account, character);
                break;
            case Client110GrowthSupportPackets.SongOfBladeEventId:
                AddSongOfBlade851Notices(frames, state, catalog.SongOfBlade851, account, character);
                if (catalog.Levelup368 is not null && state.Levelup368.DesignatedCharacterId != 0)
                    AddLevelup368Notices(frames, state, catalog.Levelup368, account, character);
                break;
            case Client110GrowthSupportPackets.NewRoadmapEventId:
                AddRoadmap619Notice(frames, state);
                break;
        }
    }

    private static void AddLevelup368Notices(
        List<(byte Class, ushort Opcode, byte[] Body)> frames,
        Client110GrowthSupportState state,
        Client110Levelup368Config? config,
        LocalAccountSnapshot? account,
        LocalCharacter? character,
        bool showFirstLoginPopupOnce = false)
    {
        frames.Add((0, Client110GrowthSupportPackets.LevelupCharacterNoticeOpcode,
            Client110GrowthSupportPackets.LevelupCharacterNotice1588(
                ToLevelupCharacter1588(state, account))));
        if (character is not null)
        {
            frames.Add((0, Client110GrowthSupportPackets.LevelupInfoNoticeOpcode,
                Client110GrowthSupportPackets.LevelupInfoNotice1589(
                    ToLevelupInfo1589(state, config, character, showFirstLoginPopupOnce))));
        }
    }

    private static void AddSongOfBlade851Notices(
        List<(byte Class, ushort Opcode, byte[] Body)> frames,
        Client110GrowthSupportState state,
        Client110SongOfBlade851Config? config,
        LocalAccountSnapshot? account,
        LocalCharacter? character)
    {
        frames.Add((0, Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
            Client110GrowthSupportPackets.SongOfBladeCharactersNotice2100(
                ToSongOfBladeCharacters2100(state, account))));
        if (character is not null)
        {
            frames.Add((0, Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
                ToSongOfBladeProgressNotice2100(state, config, character)));
        }
    }

    private static void AddRoadmap619Notice(
        List<(byte Class, ushort Opcode, byte[] Body)> frames,
        Client110GrowthSupportState state)
    {
        frames.Add((0, Client110GrowthSupportPackets.NewRoadmapInfoNoticeOpcode,
            Client110GrowthSupportPackets.NewRoadmapInfoNotice2214(ToRoadmapBoughtCounts(state))));
    }

    public static Client110LevelupCharacter1588Notice ToLevelupCharacter1588(
        Client110GrowthSupportState state,
        LocalAccountSnapshot? account)
    {
        var lv = state.Levelup368.Normalize();
        if (lv.DesignatedCharacterId == 0)
            return new(-1, 0, false, false, false, "");

        var designated = account?.Characters.FirstOrDefault(c => c.Id == lv.DesignatedCharacterId)
            ?? (account?.Selected?.Id == lv.DesignatedCharacterId ? account.Selected : null);
        short level = designated is not null ? (short)Math.Clamp((int)designated.Level, 1, short.MaxValue) : (short)1;
        string name = designated?.Name ?? lv.DesignatedCharacterName;
        bool isCurrent = account?.Selected?.Id == lv.DesignatedCharacterId;
        return new(checked((int)lv.DesignatedCharacterId), level, true, isCurrent, false, name);
    }

    public static Client110LevelupInfo1589Notice ToLevelupInfo1589(
        Client110GrowthSupportState state,
        Client110Levelup368Config? config,
        LocalCharacter? character,
        bool showFirstLoginPopupOnce = false)
    {
        var lv = state.Levelup368.Normalize();
        if (config is null || character is null || lv.DesignatedCharacterId != character.Id)
            return new(false, 0, [], false);

        var rows = new Client110LevelupTierRow[config.LevelRewards.Length];
        for (int i = 0; i < config.LevelRewards.Length; i++)
        {
            var t = config.LevelRewards[i];
            rows[i] = new Client110LevelupTierRow(
                t.RequiredLevel,
                Achieved: character.Level >= t.RequiredLevel,
                Claimed: lv.ClaimedLevels.Contains(t.RequiredLevel));
        }

        // DNF.exe 0x1421c5399 实证：Enabled=1 且 FirstLoginClaimed=0 时客户端每次收到 N1589 均强制 OpenUI(0x978)。
        // 仅在首次自动发放首登礼盒当次传 false 提醒一次，其余时间按已持久化状态（或无首登礼盒配置时直接 true）下发。
        bool effectiveFirstLoginClaimed = !showFirstLoginPopupOnce && (lv.FirstLoginClaimed || config.FirstLoginReward is null);
        return new(
            Enabled: true,
            CurrentLevel: (short)Math.Clamp((int)character.Level, 1, short.MaxValue),
            Tiers: rows,
            FirstLoginClaimed: effectiveFirstLoginClaimed,
            SpecValue: 0,
            TailFlag: false);
    }

    public static Client110SongOfBladeCharacterEntry[] ToSongOfBladeCharacters2100(
        Client110GrowthSupportState state,
        LocalAccountSnapshot? account = null)
    {
        // DNF.exe 0x1494d00 / 0x1497240 实证：
        //   byte[0] = ServerGroup (与 CUser+0x454 比对，110CN 固定为 DefaultServerGroup=1)
        //   I32[1]  = 选角列表 0-based DisplayIndex (传入 CharacterListManager::GetByIndex 0x40f100)
        //   byte[5] = IsBlade (0=一般活动角色 / 1=利剑出鞘角色)
        //   String  = GB18030 角色名
        var chars = state.SongOfBlade851.Normalize().Characters;
        var entries = new List<Client110SongOfBladeCharacterEntry>(chars.Length);
        byte serverGroup = checked((byte)Client110ChannelDirectoryPackets.DefaultServerGroup);
        for (int i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (account is not null)
            {
                int displayIndex = -1;
                string resolvedName = c.CharacterName;
                for (int idx = 0; idx < account.Characters.Length; idx++)
                {
                    if (account.Characters[idx].Id == c.CharacterId)
                    {
                        displayIndex = idx;
                        resolvedName = account.Characters[idx].Name;
                        break;
                    }
                }
                if (displayIndex < 0)
                    continue;
                entries.Add(new Client110SongOfBladeCharacterEntry(serverGroup, displayIndex, c.IsBlade == true, resolvedName));
            }
            else
            {
                entries.Add(new Client110SongOfBladeCharacterEntry(serverGroup, checked((int)c.CharacterId), c.IsBlade == true, c.CharacterName));
            }
        }
        return [.. entries];
    }

    public static byte[] ToSongOfBladeProgressNotice2100(
        Client110GrowthSupportState state,
        Client110SongOfBlade851Config? config,
        LocalCharacter? character)
    {
        if (config is null || character is null || state.SongOfBlade851.FindCharacter(character.Id) is null)
            return Client110GrowthSupportPackets.SongOfBladeProgressNotice2100(0, null, completedFlag: false);

        var cp = state.SongOfBlade851.GetProgress(character.Id);
        var slots = new Dictionary<int, Client110SongOfBladeMissionSlot>(config.Missions.Length);
        int coreTotal = 0;
        int coreClaimed = 0;
        for (int i = 0; i < config.Missions.Length; i++)
        {
            var m = config.Missions[i];
            int progress = cp.GetProgress(m.Index);
            bool claimed = cp.IsClaimed(m.Index);
            slots[m.Index] = new Client110SongOfBladeMissionSlot(progress, claimed ? (sbyte)1 : (sbyte)0);
            if (m.Category == 2)
            {
                coreTotal++;
                if (claimed) coreClaimed++;
            }
        }
        bool allCoreDone = coreTotal > 0 && coreClaimed >= coreTotal;
        return Client110GrowthSupportPackets.SongOfBladeProgressNotice2100(coreClaimed, slots, completedFlag: allCoreDone);
    }

    public static Dictionary<int, int> ToRoadmapBoughtCounts(Client110GrowthSupportState state)
    {
        var map = state.Roadmap619.Normalize().BoughtCounts;
        var dict = new Dictionary<int, int>(map?.Count ?? 0);
        if (map is not null)
        {
            foreach (var (k, v) in map)
            {
                if (int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                    dict[idx] = v;
            }
        }
        return dict;
    }

    private sealed class RosterSyncHandler(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!context.Client110Bridge)
                return await inner.HandleAsync(packet, context, token);

            // DNF.exe 0x1414977fa..0x14149783c 实证：客户端收到 N2(角色列表) 切入选角界面瞬间会立刻检查
            // N2100(subType=3) 的已指定角色数 (< MaxCharacters=2 则强制 OpenUI(0x517))。
            // 先捕获 inner 响应帧，在 N2(Class=0, Opcode=2) 之前插入 N108 + N1588 + N2100(3)，消除选角弹窗竞态。
            var buffered = new List<byte[]>(4);
            var capturingContext = context with
            {
                SendAsync = (frame, _) =>
                {
                    buffered.Add(frame);
                    return ValueTask.CompletedTask;
                },
                SendCompletedAsync = null,
                TrySendBatch = null
            };

            var result = await inner.HandleAsync(packet, capturingContext, token);
            if (packet.Opcode == 5 && result.Outcome == "LocalEntryCreated")
            {
                await TryDesignateCreatedEventCharacterAsync(packet, context, catalog, festival, token);
            }
            List<(byte Class, ushort Opcode, byte[] Body)>? growthFrames = null;
            if (result.Outcome is "LocalEntryList" or "LocalEntryCreated" or "LocalEntryDeleted" or "LocalEntryReturned")
            {
                growthFrames = await BuildRosterFramesAsync(context, packet.Sequence, catalog, festival, battlePass, clock, token);
            }

            int rosterNoticeIndex = -1;
            if (growthFrames is { Count: > 0 })
            {
                for (int i = 0; i < buffered.Count; i++)
                {
                    var raw = buffered[i];
                    if (raw.Length >= 13
                        && raw[0] == 0
                        && BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1, 2)) == 2)
                    {
                        rosterNoticeIndex = i;
                        break;
                    }
                }
            }

            if (rosterNoticeIndex >= 0)
            {
                for (int i = 0; i < rosterNoticeIndex; i++)
                    await context.SendAsync(buffered[i], token);
                await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, growthFrames!, token);
                for (int i = rosterNoticeIndex; i < buffered.Count; i++)
                    await context.SendAsync(buffered[i], token);
            }
            else
            {
                for (int i = 0; i < buffered.Count; i++)
                    await context.SendAsync(buffered[i], token);
                if (growthFrames is { Count: > 0 })
                    await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, growthFrames, token);
            }
            return result;
        }
    }

    // DNF.exe 0x1406f0901..0x1406f0a88 / 0x142eaeeb0 / 0x1421c7740 实证：
    // 0x6f099b..0x6f09a7 根据与 C681 相同的选择开关生成 C5 options[9]。
    // 双开时 1=一般、2=利剑。由 851 一次性联动首个 368 绑定，避免失败时只扣掉 368。
    private static async ValueTask TryDesignateCreatedEventCharacterAsync(
        WirePacket packet,
        RouteContext context,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        CancellationToken token)
    {
        byte eventMode;
        string createdName;
        try
        {
            var createReq = Client110EntryPackets.ReadCreateRequest(packet.Body);
            eventMode = Client110EntryPackets.ReadCreateEventMode(createReq.Job, createReq.Options);
            createdName = createReq.Name;
        }
        catch (ProtocolException)
        {
            return;
        }

        if (eventMode is not (1 or 2))
            return;

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        int displayIndex = -1;
        for (int i = 0; i < account.Characters.Length; i++)
        {
            if (string.Equals(account.Characters[i].Name, createdName, StringComparison.Ordinal))
            {
                displayIndex = i;
                break;
            }
        }
        if (displayIndex < 0)
            return;

        var created = account.Characters[displayIndex];
        var activeIds = festival.GetActiveEventIds();
        bool active851 = catalog.SongOfBlade851 is not null
            && activeIds.Contains(Client110GrowthSupportPackets.SongOfBladeEventId);
        bool active368 = catalog.Levelup368 is not null
            && activeIds.Contains(Client110GrowthSupportPackets.LevelupEventId);

        try
        {
            if (active851)
            {
                await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(
                        packet.Sequence,
                        Client110GrowthSupportOperation.SongOfBlade851Designate,
                        Arg0: displayIndex,
                        Arg1: eventMode - 1),
                    token);
            }
            else if (active368)
            {
                await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(
                        packet.Sequence,
                        Client110GrowthSupportOperation.Levelup368Designate,
                        Arg0: checked((int)created.Id)),
                    token);
            }
        }
        catch (NotSupportedException) { }
    }

    private sealed class DepartureFlushHandler(IFrameHandler inner, Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Client110Bridge && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } ch } account)
            {
                int addSec = ConsumeOnlineSeconds(context.Session, account, ch, clock());
                if (addSec > 0)
                {
                    try
                    {
                        uint fame = ResolveFame(context.Session, account, ch);
                        await context.Session.SubmitAsync(
                            new Client110GrowthSupportCommand(
                                packet.Sequence,
                                Client110GrowthSupportOperation.Sync,
                                AddOnlineSeconds: addSec,
                                CurrentFame: fame),
                            token);
                    }
                    catch (NotSupportedException) { }
                }
            }
            return await inner.HandleAsync(packet, context, token);
        }
    }

    internal static async ValueTask RecordDungeonClearAsync(
        RouteContext context,
        ushort sequence,
        uint dungeonId,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock,
        bool includeProperMonsterKills,
        CancellationToken token)
    {
        if (!context.Client110Bridge || catalog.SongOfBlade851 is null || dungeonId == 0u)
            return;
        if (!festival.GetActiveEventIds().Contains(Client110GrowthSupportPackets.SongOfBladeEventId))
            return;
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } ch } account)
            return;

        var now = clock();
        int addSec = ConsumeOnlineSeconds(context.Session, account, ch, now);
        uint fame = ResolveFame(context.Session, account, ch);
        try
        {
            var finalEffect = await context.Session.SubmitAsync(
                new Client110GrowthSupportCommand(
                    sequence,
                    Client110GrowthSupportOperation.SongOfBlade851GameplayProgress,
                    AddOnlineSeconds: addSec,
                    CurrentFame: fame,
                    ProgressKind: Client110GrowthProgressKind.DungeonClear,
                    ProgressTargetId: dungeonId,
                    ProgressDelta: 1),
                token);

            if (includeProperMonsterKills)
            {
                finalEffect = await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(
                        sequence,
                        Client110GrowthSupportOperation.SongOfBlade851GameplayProgress,
                        CurrentFame: fame,
                        ProgressKind: Client110GrowthProgressKind.MonsterKill,
                        ProgressTargetId: dungeonId,
                        ProgressDelta: 15),
                    token);
            }

            if (finalEffect.Outcome is Client110GrowthSupportOutcome { Accepted: true } outcome
                && outcome.State.SongOfBlade851.FindCharacter(ch.Id) is not null)
            {
                await Client110FestivalItemsModule.SendNoticeAsync(
                    context,
                    Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
                    sequence,
                    ToSongOfBladeProgressNotice2100(outcome.State, catalog.SongOfBlade851, ch),
                    token);
            }
        }
        catch (NotSupportedException) { }
    }

    private static async ValueTask ProjectClearAsync(RouteContext context, ushort sequence, LocalDungeonState run,
        Client110PartyClearProgress? committed, Client110GrowthSupportCatalogData catalog, Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock, CancellationToken token)
    {
        if (catalog.SongOfBlade851 is not { } config || run.Definition is not { Id: > 0 } dungeon
            || Client110GrowthSupportRules.LegionAndRaidManagedDungeonIds.Contains(dungeon.Id))
            return;
        if (committed is null)
        {
            await RecordDungeonClearAsync(context, sequence, dungeon.Id, catalog, festival, clock, includeProperMonsterKills: true, token);
            return;
        }
        if (committed.Growth is { } growth && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is { } ch
            && growth.SongOfBlade851.FindCharacter(ch.Id) is not null)
            await Client110FestivalItemsModule.SendNoticeAsync(context, Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
                sequence, ToSongOfBladeProgressNotice2100(growth, config, ch), token);
    }

    private sealed class GameplayActionProgressHandler(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || catalog.SongOfBlade851 is null)
                return result;
            if (!festival.GetActiveEventIds().Contains(Client110GrowthSupportPackets.SongOfBladeEventId))
                return result;
            if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } ch } account)
                return result;

            Client110GrowthProgressKind kind = Client110GrowthProgressKind.None;
            // C2012 also handles level transfers. Only a committed feed (normal or perfect) counts for 851.
            if (packet.Opcode == Client110GrowthPackets.OptionGrowthOpcode
                && result.Outcome == Client110GrowthModule.OptionGrowthSucceeded
                && Client110GrowthPackets.ReadOptionGrowth110(packet.Body).GrowType == 0)
            {
                kind = Client110GrowthProgressKind.EquipmentGrowth;
            }
            else if (packet.Opcode == Client110MainMissionPackets.Command
                && (result.Outcome.Contains("Claim", StringComparison.OrdinalIgnoreCase)
                    || result.Outcome.Contains("Reward", StringComparison.OrdinalIgnoreCase)
                    || result.Outcome.Contains("Applied", StringComparison.OrdinalIgnoreCase)))
            {
                kind = Client110GrowthProgressKind.DailyMissionComplete;
            }

            if (kind == Client110GrowthProgressKind.None)
                return result;

            try
            {
                var now = clock();
                int addSec = ConsumeOnlineSeconds(context.Session, account, ch, now);
                uint fame = ResolveFame(context.Session, account, ch);
                var effect = await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(
                        packet.Sequence,
                        Client110GrowthSupportOperation.SongOfBlade851GameplayProgress,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame,
                        ProgressKind: kind,
                        ProgressDelta: 1),
                    token);
                if (effect.Outcome is Client110GrowthSupportOutcome { Accepted: true } outcome
                    && outcome.State.SongOfBlade851.FindCharacter(ch.Id) is not null)
                {
                    await Client110FestivalItemsModule.SendNoticeAsync(
                        context,
                        Client110GrowthSupportPackets.SongOfBladeInfoNoticeOpcode,
                        packet.Sequence,
                        ToSongOfBladeProgressNotice2100(outcome.State, catalog.SongOfBlade851, ch),
                        token);
                }
            }
            catch (NotSupportedException) { }

            return result;
        }
    }

    private sealed class LevelUpRewardHandler(
        IFrameHandler inner,
        Client110GrowthSupportCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeAcc = context.Client110Bridge ? context.Session.Snapshot.Get<LocalAccountSnapshot>() : null;
            ushort beforeCharId = beforeAcc?.Selected?.Id ?? 0;
            byte beforeLevel = beforeAcc?.Selected?.Level ?? 0;

            var result = await inner.HandleAsync(packet, context, token);
            if (!context.Client110Bridge || catalog.Levelup368 is null || beforeCharId == 0)
                return result;

            var afterAcc = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (afterAcc?.Selected is not { } afterChar
                || beforeAcc is null
                || beforeAcc.OwnerGuid != afterAcc.OwnerGuid
                || beforeAcc.Epoch != afterAcc.Epoch
                || afterChar.Id != beforeCharId
                || afterChar.Level <= beforeLevel
                || !LocalEntryRules.Owns(afterAcc, context.Session.Id))
                return result;

            if (!festival.GetActiveEventIds().Contains(Client110GrowthSupportPackets.LevelupEventId))
                return result;

            try
            {
                var now = clock();
                int addSec = ConsumeOnlineSeconds(context.Session, afterAcc, afterChar, now);
                uint fame = ResolveFame(context.Session, afterAcc, afterChar);
                var effect = await context.Session.SubmitAsync(
                    new Client110GrowthSupportCommand(
                        packet.Sequence,
                        Client110GrowthSupportOperation.Sync,
                        AddOnlineSeconds: addSec,
                        CurrentFame: fame,
                        AutoClaimFirstLogin368: true),
                    token);
                if (effect.Outcome is Client110GrowthSupportOutcome { Accepted: true } outcome
                    && outcome.State.Levelup368.DesignatedCharacterId == afterChar.Id)
                {
                    var latestAcc = outcome.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>() ?? afterAcc;
                    var latestChar = latestAcc.Selected ?? afterChar;
                    var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(2);
                    AddLevelup368Notices(frames, outcome.State, catalog.Levelup368, latestAcc, latestChar,
                        showFirstLoginPopupOnce: outcome.AckValue0 == 1);
                    if (frames.Count > 0)
                        await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, frames, token);
                    if (outcome.MailDelivered)
                        await TrySendMailAlarmAsync(context, packet.Sequence, token);
                }
            }
            catch (NotSupportedException) { }

            return result;
        }
    }

    private static uint ResolveFame(GameSession session, LocalAccountSnapshot account, LocalCharacter character)
    {
        var assets = session.Snapshot.Get<LocalAssetsSnapshot>();
        return LocalActorProjection.ResolveClient110Fame(account, character, assets);
    }

    private static int ConsumeOnlineSeconds(GameSession session, LocalAccountSnapshot account, LocalCharacter character, DateTimeOffset now)
    {
        var tracker = OnlineTrackers.GetOrCreateValue(session);
        if (!tracker.Initialized || tracker.OwnerGuid != account.OwnerGuid || tracker.Epoch != account.Epoch || tracker.CharacterId != character.Id)
        {
            tracker.OwnerGuid = account.OwnerGuid;
            tracker.Epoch = account.Epoch;
            tracker.CharacterId = character.Id;
            tracker.LastFlushUtc = now;
            tracker.Initialized = true;
            return 0;
        }
        double elapsed = (now - tracker.LastFlushUtc).TotalSeconds;
        if (elapsed < 1.0)
            return 0;
        int delta = (int)Math.Clamp(Math.Floor(elapsed), 0, 14400);
        tracker.LastFlushUtc = tracker.LastFlushUtc.AddSeconds(delta);
        return delta;
    }

    private static void AddInventoryDeltas(
        List<(byte Class, ushort Opcode, byte[] Body)> bodies,
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot assets)
    {
        foreach (var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before, assets))
            bodies.Add((0, frame.Opcode, frame.Body));
        if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } cargoChange)
            bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, cargoChange));
    }

    private static async ValueTask TrySendMailAlarmAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        try
        {
            var alarmEffect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
            if (alarmEffect.Outcome is LocalMailAlarmOutcome { Plan: { } plan })
            {
                if (plan.Count is { } count)
                {
                    await Client110FestivalItemsModule.SendNoticeAsync(
                        context, 99, sequence, LocalMailPackets.AlarmCount(count), token);
                }
                await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
            }
        }
        catch (NotSupportedException) { }
    }
}
