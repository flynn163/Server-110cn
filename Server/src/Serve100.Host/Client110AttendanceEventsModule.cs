using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110AttendanceEventsSupport(Client110AttendanceEventCatalogData Catalog)
{
    public static Client110AttendanceEventsSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110AttendanceEventCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException)
        {
            return new(Client110AttendanceEventCatalogData.Empty);
        }
        catch (InvalidDataException)
        {
            return new(Client110AttendanceEventCatalogData.Empty);
        }
    }
}

/// <summary>
/// 110CN 每日签到(2370)、累积在线(313)、每周奔跑(2208)、活动中心(C2153/N2451)
/// 以及战令好友助力(C1772/N1863)与背包激活券(C507 Action=243) Host 协调模块。
/// </summary>
public static class Client110AttendanceEventsModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> CommandRoutes(
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        Client110GrowthSupportCatalogData? growthSupportCatalog = null)
    {
        yield return GameRoute(Client110AttendanceEventPackets.DailyAttendanceCommandOpcode,
            LocalSessionProjectionGate.Serialize(new DailyAttendance1288Handler(catalog, festival, battlePass, clock)));
        yield return GameRoute(Client110AttendanceEventPackets.WeeklyAttendanceCommandOpcode,
            LocalSessionProjectionGate.Serialize(new WeeklyAttendance1107Handler(catalog, festival, battlePass, clock)));
        yield return GameRoute(Client110AttendanceEventPackets.EventSpecialRewardOpcode,
            LocalSessionProjectionGate.Serialize(new EventSpecialReward681Handler(catalog, growthSupportCatalog, festival, battlePass, clock)));
        yield return GameRoute(Client110AttendanceEventPackets.EventCenterCommandOpcode,
            LocalSessionProjectionGate.Serialize(new EventCenter2153Handler(catalog, festival, battlePass, clock)));
    }

    public static IFrameHandler WrapDeparture(
        IFrameHandler inner,
        Func<DateTimeOffset> clock)
        => new DepartureFlushHandler(inner, clock);

    public static IFrameHandler WrapDungeonClear(
        IFrameHandler inner,
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock)
        => new Client110DungeonClearHandler(inner, (context, sequence, _, committed, token) =>
            ProjectClearAsync(context, sequence, committed, catalog, festival, clock, token));

    internal static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        if (!context.Client110Bridge)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var now = clock();
        var activeSet = GetActiveEventSet(festival, battlePass, now);
        bool autoAttend2370 = activeSet.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId)
            && catalog.Daily2370 is { AutoSendDailyReward: true };
        Client110AttendanceEventsState state = Client110AttendanceEventsState.Empty;
        bool mailDelivered = false;
        string? phaseCheckinNotice = null;
        LocalAccountSnapshot effectiveAccount = account;
        try
        {
            var effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(
                    sequence,
                    Client110AttendanceOperation.Sync,
                    Arg0: autoAttend2370 ? 1 : 0,
                    Arg1: (int)festival.ContentPhase),
                token);
            if (effect.Outcome is Client110AttendanceEventsOutcome outcome)
            {
                state = outcome.State;
                mailDelivered = outcome.Accepted && outcome.MailDelivered;
                if (outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.PhaseCheckinNotice))
                    phaseCheckinNotice = outcome.PhaseCheckinNotice;
                if (outcome.Account is { } updatedAcc)
                    effectiveAccount = updatedAcc;
            }
        }
        catch (NotSupportedException)
        {
            state = Client110AttendanceEventsRules.NormalizeForTime(null, catalog, battlePass?.Invoke(), now);
        }

        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>(6);

        if (activeSet.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId) && catalog.Daily2370 is { } dailyCfg)
        {
            frames.Add((0, Client110AttendanceEventPackets.DailyAttendanceNoticeOpcode,
                Client110AttendanceEventPackets.DailyAttendanceNotice1198(
                    ToDaily2370Notice(state, dailyCfg, now))));
        }

        if (activeSet.Contains(Client110AttendanceEventPackets.HoneyTimeEventId) && catalog.HoneyTime313 is not null)
        {
            frames.Add((0, Client110AttendanceEventPackets.HoneyTimeNoticeOpcode,
                Client110AttendanceEventPackets.HoneyTimeNotice1294(
                    ToHoneyTimeNotice(state))));
        }

        if (activeSet.Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId) && catalog.Weekly2208 is { } weeklyCfg)
        {
            frames.Add((0, Client110AttendanceEventPackets.WeeklyAttendanceNoticeOpcode,
                Client110AttendanceEventPackets.WeeklyAttendanceNotice1084(
                    ToWeekly2208Notice(state, weeklyCfg, now))));
        }

        frames.Add((0, Client110AttendanceEventPackets.EventCenterNoticeOpcode,
            ToEventCenterNotice(state, catalog, battlePass?.Invoke(), effectiveAccount, activeSet, now)));

        if (state.GetCharacterFatigueMileage(account.Selected.Id) is uint fatigueMileage and > 0)
        {
            frames.Add((0, Client110AttendanceEventPackets.FatigueMileageNoticeOpcode,
                Client110AttendanceEventPackets.FatigueMileageNotice4(fatigueMileage)));
        }

        if (!string.IsNullOrWhiteSpace(phaseCheckinNotice))
        {
            frames.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(phaseCheckinNotice)));
        }

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, frames, token);
        if (mailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);
    }

    internal static async ValueTask<RouteResult> HandleHoneyTime680Async(
        Client110EventRewardRequest request,
        ushort sequence,
        RouteContext context,
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        var now = clock();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var activeSet = GetActiveEventSet(festival, battlePass, now);
        if (!activeSet.Contains(Client110AttendanceEventPackets.HoneyTimeEventId)
            || catalog.HoneyTime313 is null
            || account?.Selected is null)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.EventRewardOpcode, sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0), token);
            return new("Client110HoneyTimeRejected", "HoneyTime event 313 is inactive");
        }

        bool isSync = request.Parameter0 == 0;
        var cmd = isSync
            ? new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.HoneyTime313Sync)
            : new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.HoneyTime313Claim,
                Arg0: request.Parameter0, Arg1: request.Parameter1);

        var effect = await context.Session.SubmitAsync(cmd, token);
        var outcome = effect.Outcome as Client110AttendanceEventsOutcome
            ?? throw new ProtocolException("HoneyTime owner omitted its command outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("HoneyTime account owner is retired");

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
        if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
            AddInventoryDeltas(bodies, before, assets);

        bodies.Add((0, Client110AttendanceEventPackets.HoneyTimeNoticeOpcode,
            Client110AttendanceEventPackets.HoneyTimeNotice1294(
                ToHoneyTimeNotice(outcome.State))));

        // 非对称失败红线: ACK680 成功 45B / 失败 7B
        bodies.Add((1, Client110FestivalItemsPackets.EventRewardOpcode,
            outcome.Accepted
                ? Client110FestivalItemsPackets.EventRewardAccepted45(request.EventId)
                : Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, 0)));

        if (outcome.Accepted && outcome.Account is { } latestAcc)
        {
            bodies.Add((0, Client110AttendanceEventPackets.EventCenterNoticeOpcode,
                ToEventCenterNotice(outcome.State, catalog, battlePass?.Invoke(), latestAcc, activeSet, now)));
        }

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        if (outcome.Accepted && outcome.MailDelivered)
            await TrySendMailAlarmAsync(context, sequence, token);

        string tag = isSync ? "Client110HoneyTimeSynced" : (outcome.Accepted ? "Client110HoneyTimeClaimed" : "Client110HoneyTimeRejected");
        await context.RecordResultAsync(tag, JsonSerializer.Serialize(new
        {
            request.EventId,
            request.Parameter0,
            request.Parameter1,
            outcome.Reason,
            outcome.State.HoneyTime313.DailyOnlineSeconds,
            outcome.State.HoneyTime313.DailyClaimedMask,
            outcome.State.HoneyTime313.PeriodDays,
            outcome.State.HoneyTime313.PeriodClaimedMask
        }));
        return new(tag, outcome.Reason);
    }

    internal static async ValueTask<bool> TryHandleBattlePassSocial1772Async(
        byte mode,
        byte aux,
        ushort sequence,
        RouteContext context,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        CancellationToken token)
    {
        SessionResult effect;
        try
        {
            effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.BattlePassCommunity, mode, aux), token);
        }
        catch (NotSupportedException)
        {
            return false;
        }

        var outcome = effect.Outcome as Client110AttendanceEventsOutcome
            ?? throw new ProtocolException("Battle Pass community owner omitted outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("Battle Pass account owner is retired");

        var now = clock();
        await Client110FestivalItemsModule.SendNoticeAsync(
            context,
            Client110MallGiftPackets.BattlePassExpInfoNoticeOpcode,
            sequence,
            ToBattlePassCommunityNotice(outcome.State, now),
            token);
        await Client110FestivalItemsModule.SendAckAsync(
            context,
            Client110MallGiftPackets.BattlePassSocialOpcode,
            sequence,
            outcome.Accepted ? LocalBattlePassPackets.Acknowledged() : LocalBattlePassPackets.Rejected(),
            token);

        if (outcome.Accepted && outcome.BattlePassChanged
            && battlePass?.Invoke() is { } passDef
            && (outcome.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>()) is { Selected: not null } acc)
        {
            await Client110MallGiftModule.ProjectBattlePass110Async(context, sequence, acc, passDef, token);
        }
        else if (!outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.Reason))
        {
            await context.RecordResultAsync("Client110BattlePassSocialRejected", outcome.Reason);
            string notice = outcome.Reason is "AttendanceEventsPrepare" or "AssetsPrepare" or "PersistenceFailure"
                ? "战令助力状态保存失败，请稍后重试"
                : outcome.Reason;
            await Client110FestivalItemsModule.SendNoticeAsync(
                context,
                LocalServerNoticePackets.Opcode,
                sequence,
                LocalServerNoticePackets.Announcement(notice),
                token);
        }
        return true;
    }

    internal static async ValueTask<RouteResult> HandleBattlePassTicket243Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        Func<LocalBattlePassDefinition?>? battlePass,
        CancellationToken token)
    {
        if (dto.List != 0)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110BattlePassTicketRejected", "Battle Pass voucher must be in ordinary bag");
        }

        SessionResult effect;
        try
        {
            effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.BattlePassTicketActivate, dto.Slot, (int)dto.Action), token);
        }
        catch (NotSupportedException)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110BattlePassTicketRejected", "Battle Pass voucher executor unavailable");
        }

        var outcome = effect.Outcome as Client110AttendanceEventsOutcome
            ?? throw new ProtocolException("Battle Pass ticket owner omitted outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("Battle Pass account owner is retired");

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
        {
            (1, Client110FestivalItemsPackets.ItemActionOpcode,
                outcome.Accepted ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
        };
        if (outcome.Accepted && outcome.Before is { } before && outcome.Assets is { } assets)
            AddInventoryDeltas(bodies, before, assets);
        else if (!outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.Reason))
            bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(outcome.Reason)));

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);

        if (outcome.Accepted && battlePass?.Invoke() is { } passDef && outcome.Account is { Selected: not null } acc)
        {
            var pass = LocalBattlePassRules.Bind(acc.Premium.BattlePass, passDef);
            var codes = new List<uint>(2);
            if (pass.Deluxe) codes.Add(passDef.BuyCode);
            if (pass.Advanced) codes.Add(checked(passDef.BuyCode + 1));
            if (codes.Count > 0)
            {
                await Client110FestivalItemsModule.SendNoticeAsync(
                    context,
                    Client110MallGiftPackets.PurchasedCodesNoticeOpcode,
                    sequence,
                    LocalBattlePassPackets.PurchasedCodes(codes),
                    token);
            }
            await Client110MallGiftModule.ProjectBattlePass110Async(context, sequence, acc, passDef, token);
        }

        return new(outcome.Accepted ? "Client110BattlePassTicketActivated" : "Client110BattlePassTicketRejected", outcome.Reason);
    }

    internal static async ValueTask<RouteResult> HandleAccountCargoUpgrade149Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        Client110AttendanceEventCatalogData? attendanceCatalog,
        CancellationToken token)
    {
        if (dto.List != 0)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110AccountCargoUpgradeRejected", "Account cargo upgrade voucher must be in ordinary bag");
        }

        int verifiedFlag = 0;
        if (attendanceCatalog is not null
            && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snapAssets
            && LocalItemRules.All(snapAssets).SingleOrDefault(r => r.Location == 0 && r.Slot == dto.Slot) is { } row
            && attendanceCatalog.IsAccountCargoUpgradeVoucher(row.Template.TemplateId))
        {
            verifiedFlag = 1;
        }

        SessionResult effect;
        try
        {
            effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.AccountCargoVoucherUpgrade, dto.Slot, verifiedFlag), token);
        }
        catch (NotSupportedException)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110AccountCargoUpgradeRejected", "Account cargo upgrade voucher executor unavailable");
        }

        var outcome = effect.Outcome as Client110AttendanceEventsOutcome
            ?? throw new ProtocolException("Account cargo upgrade owner omitted outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("Account cargo upgrade owner is retired");

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
        {
            (1, Client110FestivalItemsPackets.ItemActionOpcode,
                outcome.Accepted ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
        };
        if (outcome.Accepted && outcome.Before is { } before && outcome.Assets is { } assets)
        {
            AddInventoryDeltas(bodies, before, assets);
        }
        else if (!outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.Reason))
        {
            bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(outcome.Reason)));
        }

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        if (outcome.Accepted && outcome.Assets is { AccountCargoCapacity: > 0 } upgradedAssets)
            await Client110FestivalItemsModule.SendCargo188Async(context, sequence, upgradedAssets, 12, token);

        return new(outcome.Accepted ? "Client110AccountCargoUpgraded" : "Client110AccountCargoUpgradeRejected", outcome.Reason);
    }

    internal static async ValueTask<RouteResult> HandleFatigueMileage308Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        Client110AttendanceEventCatalogData? attendanceCatalog,
        CancellationToken token)
    {
        if (dto.List != 0)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110FatigueMileageRejected", "Fatigue mileage item must be in ordinary bag");
        }

        int resolvedPoints = 0;
        if (attendanceCatalog is not null
            && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snapAssets
            && LocalItemRules.All(snapAssets).SingleOrDefault(r => r.Location == 0 && r.Slot == dto.Slot) is { } row)
        {
            resolvedPoints = checked((int)attendanceCatalog.GetFatigueMileageAmount(row.Template.TemplateId));
        }

        SessionResult effect;
        try
        {
            effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.AddFatigueMileage, dto.Slot, resolvedPoints), token);
        }
        catch (NotSupportedException)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110FatigueMileageRejected", "Fatigue mileage executor unavailable");
        }

        var outcome = effect.Outcome as Client110AttendanceEventsOutcome
            ?? throw new ProtocolException("Fatigue mileage owner omitted outcome");
        if (outcome.Reason == "LeaseLost")
            throw new ProtocolException("Fatigue mileage owner is retired");

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
        {
            (1, Client110FestivalItemsPackets.ItemActionOpcode,
                outcome.Accepted ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
        };
        if (outcome.Accepted && outcome.Before is { } before && outcome.Assets is { } assets)
        {
            AddInventoryDeltas(bodies, before, assets);
            bodies.Add((0, Client110AttendanceEventPackets.FatigueMileageNoticeOpcode,
                Client110AttendanceEventPackets.FatigueMileageNotice4(outcome.CharacterFatigueMileage)));
        }
        else if (!outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.Reason))
        {
            bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(outcome.Reason)));
        }

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        return new(outcome.Accepted ? "Client110FatigueMileageAdded" : "Client110FatigueMileageRejected", outcome.Reason);
    }

    private sealed class DailyAttendance1288Handler(
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110DailyAttendanceRequest req;
            try
            {
                req = Client110AttendanceEventPackets.ReadDailyAttendance1288(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.DailyAttendanceCommandOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.DailyAttendanceRejected3(), token);
                return new("Client110DailyAttendanceRejected", ex.Message);
            }

            var now = clock();
            var activeSet = GetActiveEventSet(festival, battlePass, now);
            if (!activeSet.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId) || catalog.Daily2370 is not { } dailyCfg)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.DailyAttendanceCommandOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.DailyAttendanceRejected3(), token);
                return new("Client110DailyAttendanceRejected", "Daily attendance event 2370 is inactive");
            }

            var effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(packet.Sequence, Client110AttendanceOperation.Daily2370Claim, req.Action, req.Parameter), token);
            var outcome = effect.Outcome as Client110AttendanceEventsOutcome
                ?? throw new ProtocolException("Daily attendance owner omitted outcome");
            if (outcome.Reason == "LeaseLost")
                throw new ProtocolException("Daily attendance account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
                AddInventoryDeltas(bodies, before, assets);

            bodies.Add((0, Client110AttendanceEventPackets.DailyAttendanceNoticeOpcode,
                Client110AttendanceEventPackets.DailyAttendanceNotice1198(
                    ToDaily2370Notice(outcome.State, dailyCfg, now))));
            bodies.Add((1, Client110AttendanceEventPackets.DailyAttendanceCommandOpcode,
                outcome.Accepted
                    ? Client110AttendanceEventPackets.DailyAttendanceAccepted6(0, 0)
                    : Client110AttendanceEventPackets.DailyAttendanceRejected3()));

            if (outcome.Account is { } acc)
            {
                bodies.Add((0, Client110AttendanceEventPackets.EventCenterNoticeOpcode,
                    ToEventCenterNotice(outcome.State, catalog, battlePass?.Invoke(), acc, activeSet, now)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            if (outcome.Accepted && outcome.MailDelivered)
                await TrySendMailAlarmAsync(context, packet.Sequence, token);

            return new(outcome.Accepted ? "Client110DailyAttendanceClaimed" : "Client110DailyAttendanceRejected", outcome.Reason);
        }
    }

    private sealed class WeeklyAttendance1107Handler(
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try
            {
                Client110AttendanceEventPackets.ReadWeeklyAttendance1107(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.WeeklyAttendanceCommandOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.WeeklyAttendanceRejected3(), token);
                return new("Client110WeeklyAttendanceRejected", ex.Message);
            }

            var now = clock();
            var activeSet = GetActiveEventSet(festival, battlePass, now);
            if (!activeSet.Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId) || catalog.Weekly2208 is not { } weeklyCfg)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.WeeklyAttendanceCommandOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.WeeklyAttendanceRejected3(), token);
                return new("Client110WeeklyAttendanceRejected", "Weekly attendance event 2208 is inactive");
            }

            var effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(packet.Sequence, Client110AttendanceOperation.Weekly2208Attend), token);
            var outcome = effect.Outcome as Client110AttendanceEventsOutcome
                ?? throw new ProtocolException("Weekly attendance owner omitted outcome");
            if (outcome.Reason == "LeaseLost")
                throw new ProtocolException("Weekly attendance account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
                AddInventoryDeltas(bodies, before, assets);

            bodies.Add((0, Client110AttendanceEventPackets.WeeklyAttendanceNoticeOpcode,
                Client110AttendanceEventPackets.WeeklyAttendanceNotice1084(
                    ToWeekly2208Notice(outcome.State, weeklyCfg, now))));
            bodies.Add((1, Client110AttendanceEventPackets.WeeklyAttendanceCommandOpcode,
                outcome.Accepted
                    ? Client110AttendanceEventPackets.WeeklyAttendanceAccepted5(0)
                    : Client110AttendanceEventPackets.WeeklyAttendanceRejected3()));

            if (outcome.Account is { } acc)
            {
                bodies.Add((0, Client110AttendanceEventPackets.EventCenterNoticeOpcode,
                    ToEventCenterNotice(outcome.State, catalog, battlePass?.Invoke(), acc, activeSet, now)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            if (outcome.Accepted && outcome.MailDelivered)
                await TrySendMailAlarmAsync(context, packet.Sequence, token);

            return new(outcome.Accepted ? "Client110WeeklyAttendanceClaimed" : "Client110WeeklyAttendanceRejected", outcome.Reason);
        }
    }

    private sealed class EventSpecialReward681Handler(
        Client110AttendanceEventCatalogData catalog,
        Client110GrowthSupportCatalogData? growthSupportCatalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EventSpecialReward681Request req;
            try
            {
                req = Client110AttendanceEventPackets.ReadEventSpecialReward681(packet.Body);
            }
            catch (ProtocolException ex)
            {
                // 非对称红线：ACK681 失败必须 47B
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.EventSpecialRewardOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.EventSpecialReward681Rejected47(0), token);
                return new("Client110EventSpecialRewardRejected", ex.Message);
            }

            if (growthSupportCatalog is not null && Client110GrowthSupportModule.IsGrowthSupportEventId(req.EventId))
            {
                return await Client110GrowthSupportModule.HandleEventSpecialReward681Async(
                    req, packet.Sequence, context, growthSupportCatalog, festival, clock, token);
            }

            var now = clock();
            var activeSet = GetActiveEventSet(festival, battlePass, now);
            if (req.EventId != Client110AttendanceEventPackets.WeeklyAttendanceEventId
                || !activeSet.Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId)
                || catalog.Weekly2208 is not { } weeklyCfg)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110AttendanceEventPackets.EventSpecialRewardOpcode,
                    packet.Sequence, Client110AttendanceEventPackets.EventSpecialReward681Rejected47(req.EventId), token);
                return new("Client110EventSpecialRewardRejected", $"Event {req.EventId} special reward is not active");
            }

            var effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(packet.Sequence, Client110AttendanceOperation.Weekly2208ClaimSpecial), token);
            var outcome = effect.Outcome as Client110AttendanceEventsOutcome
                ?? throw new ProtocolException("Weekly special reward owner omitted outcome");
            if (outcome.Reason == "LeaseLost")
                throw new ProtocolException("Weekly special reward account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Accepted && outcome.AssetsChanged && outcome.Before is { } before && outcome.Assets is { } assets)
                AddInventoryDeltas(bodies, before, assets);

            bodies.Add((0, Client110AttendanceEventPackets.WeeklyAttendanceNoticeOpcode,
                Client110AttendanceEventPackets.WeeklyAttendanceNotice1084(
                    ToWeekly2208Notice(outcome.State, weeklyCfg, now))));
            bodies.Add((1, Client110AttendanceEventPackets.EventSpecialRewardOpcode,
                outcome.Accepted
                    ? Client110AttendanceEventPackets.EventSpecialReward681Accepted45(req.EventId)
                    : Client110AttendanceEventPackets.EventSpecialReward681Rejected47(req.EventId)));

            if (outcome.Account is { } acc)
            {
                bodies.Add((0, Client110AttendanceEventPackets.EventCenterNoticeOpcode,
                    ToEventCenterNotice(outcome.State, catalog, battlePass?.Invoke(), acc, activeSet, now)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            if (outcome.Accepted && outcome.MailDelivered)
                await TrySendMailAlarmAsync(context, packet.Sequence, token);

            return new(outcome.Accepted ? "Client110WeeklySpecialClaimed" : "Client110WeeklySpecialRejected", outcome.Reason);
        }
    }

    private sealed class EventCenter2153Handler(
        Client110AttendanceEventCatalogData catalog,
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EventCenterRequest req;
            try
            {
                req = Client110AttendanceEventPackets.ReadEventCenter2153(packet.Body);
            }
            catch (ProtocolException ex)
            {
                return new("Client110EventCenterRejected", ex.Message);
            }

            var now = clock();
            var effect = await context.Session.SubmitAsync(
                new Client110AttendanceEventsCommand(packet.Sequence, Client110AttendanceOperation.EventCenterAction, req.Action, req.Parameter), token);
            if (effect.Outcome is Client110AttendanceEventsOutcome { Accepted: true, Account: { } acc } outcome)
            {
                var activeSet = GetActiveEventSet(festival, battlePass, now);
                await Client110FestivalItemsModule.SendNoticeAsync(
                    context,
                    Client110AttendanceEventPackets.EventCenterNoticeOpcode,
                    packet.Sequence,
                    ToEventCenterNotice(outcome.State, catalog, battlePass?.Invoke(), acc, activeSet, now),
                    token);
                return new("Client110EventCenterApplied");
            }
            return new("Client110EventCenterIgnored");
        }
    }

    private sealed class DepartureFlushHandler(IFrameHandler inner, Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Client110Bridge && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: not null } account
                && context.Session.Snapshot.Get<Client110AttendanceClock>() is { } cursor
                && cursor.Elapsed(account, clock()) >= 1)
            {
                try
                {
                    await context.Session.SubmitAsync(
                        new Client110AttendanceEventsCommand(packet.Sequence, Client110AttendanceOperation.Sync), token);
                }
                catch (NotSupportedException) { }
            }
            return await inner.HandleAsync(packet, context, token);
        }
    }

    private static async ValueTask ProjectClearAsync(RouteContext context, ushort sequence,
        Client110PartyClearProgress? committed, Client110AttendanceEventCatalogData catalog, Client110FestivalCatalog festival,
        Func<DateTimeOffset> clock, CancellationToken token)
    {
        if (catalog.Weekly2208 is not { } config ||
            !festival.GetActiveEventIds().Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId))
            return;

        var state = committed?.Attendance;
        if (committed is null)
        {
            try
            {
                var effect = await context.Session.SubmitAsync(
                    new Client110AttendanceEventsCommand(sequence, Client110AttendanceOperation.Weekly2208DungeonClear), token);
                if (effect.Outcome is Client110AttendanceEventsOutcome { Accepted: true } outcome)
                    state = outcome.State;
            }
            catch (NotSupportedException) { return; }
        }
        if (state is not null)
            await Client110FestivalItemsModule.SendNoticeAsync(context, Client110AttendanceEventPackets.WeeklyAttendanceNoticeOpcode,
                sequence, Client110AttendanceEventPackets.WeeklyAttendanceNotice1084(ToWeekly2208Notice(state, config, clock())), token);
    }

    public static Client110DailyAttendance2370Notice ToDaily2370Notice(
        Client110AttendanceEventsState state,
        Client110DailyAttendanceConfig? config,
        DateTimeOffset now)
    {
        var daily = state.Daily2370;
        long today = Client110AttendanceEventsRules.DayPeriod(now);
        bool todayAttended = daily.LastAttendDay == today;
        int TierState(int index)
        {
            if (config is null || index >= config.AccumulateRewards.Length)
                return 0;
            if ((daily.AccumulateClaimedMask & (1u << index)) != 0)
                return 2;
            return daily.AccumulatedDays >= config.AccumulateRewards[index].RequiredDays ? 1 : 0;
        }
        int totalDays = Math.Clamp(config?.TotalDays ?? 21, 1, 35);
        int highlightDayIndex = todayAttended
            ? Math.Clamp(daily.AccumulatedDays - 1, 0, totalDays - 1)
            : (daily.AccumulatedDays >= totalDays ? 0 : Math.Clamp(daily.AccumulatedDays, 0, totalDays - 1));
        return new Client110DailyAttendance2370Notice(
            AccumulatedDays: daily.AccumulatedDays,
            Tier0State: TierState(0),
            Tier1State: TierState(1),
            Tier2State: TierState(2),
            Tier3State: TierState(3),
            DisplayParam: todayAttended ? 1 : 0,
            TodayAttended: todayAttended,
            ExtraFlag: highlightDayIndex);
    }

    public static Client110HoneyTimeNotice ToHoneyTimeNotice(Client110AttendanceEventsState state)
    {
        var h = state.HoneyTime313;
        return new Client110HoneyTimeNotice(
            DailyOnlineSeconds: h.DailyOnlineSeconds,
            DailyClaimedBitmap: h.DailyClaimedMask,
            PeriodDays: h.PeriodDays,
            PeriodClaimedBitmap: h.PeriodClaimedMask,
            DailyFlag: 0,
            PeriodFlag: 0,
            PeriodLoopCount: 0,
            UpgradeMode: false);
    }

    public static Client110WeeklyAttendance2208Notice ToWeekly2208Notice(
        Client110AttendanceEventsState state,
        Client110WeeklyAttendanceConfig? config,
        DateTimeOffset now)
    {
        var w = state.Weekly2208.Normalize();
        int duration = Math.Clamp(config?.DurationWeeks ?? 7, 1, 7);
        int reqClears = Math.Max(1, config?.RequiredDungeonClears ?? 4);
        int maxBonus = Math.Max(0, config?.MaxBonusCount ?? 3);
        int currentWeek = Client110AttendanceEventsRules.CurrentWeekly2208Week(w, config, now);

        bool canNormalAttend = !w.AttendedThisWeek && w.TotalAttendedWeeks < duration && w.DungeonClearCount >= reqClears;
        int nextBonusThreshold = reqClears * (2 + w.BonusUsedCount);
        bool canBonusAttend = w.AttendedThisWeek && w.BonusUsedCount < maxBonus && w.TotalAttendedWeeks < duration;
        bool canBonusClick = canBonusAttend && w.DungeonClearCount >= nextBonusThreshold;
        bool canSpecial = config?.SpecialReward is not null && !w.SpecialRewardClaimed && w.TotalAttendedWeeks >= 1;

        return new Client110WeeklyAttendance2208Notice(
            TotalAttendedWeeks: w.TotalAttendedWeeks,
            TotalRewardClaimedBitmap: unchecked((int)w.TotalClaimedMask),
            AttendedWeekIndices: w.AttendedWeekIndices,
            DungeonClearCount: w.DungeonClearCount,
            BonusUsedCount: w.BonusUsedCount,
            AttendedThisWeek: w.AttendedThisWeek,
            WeeklyClaimedBitmap: unchecked((int)w.WeeklyClaimedMask),
            CurrentWeek: currentWeek,
            CanAttend: canNormalAttend || canBonusClick,
            CanBonusAttend: canBonusAttend,
            CanClaimSpecialReward: canSpecial,
            AuxField0: currentWeek);
    }

    public static byte[] ToBattlePassCommunityNotice(Client110AttendanceEventsState state, DateTimeOffset now)
    {
        var c = state.BattlePassCommunity;
        bool gaveToday = c.LastGiveDay == Client110AttendanceEventsRules.DayPeriod(now);
        return Client110MallGiftPackets.BattlePassCommunityNotice8(
            gaveToday,
            c.ReceivedCount,
            (c.MilestoneClaimedMask & 1) != 0,
            (c.MilestoneClaimedMask & 2) != 0,
            (c.MilestoneClaimedMask & 4) != 0);
    }

    public static byte[] ToEventCenterNotice(
        Client110AttendanceEventsState state,
        Client110AttendanceEventCatalogData catalog,
        LocalBattlePassDefinition? battlePass,
        LocalAccountSnapshot account,
        IReadOnlySet<ushort> activeEvents,
        DateTimeOffset now)
    {
        var dismissed = state.EventCenter.Normalize().DismissedRedDots;
        var redDots = new List<Client110EventCenterRedDot>(4);

        if (activeEvents.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId) && catalog.Daily2370 is { } dailyCfg)
        {
            var notice = ToDaily2370Notice(state, dailyCfg, now);
            bool claimable = !notice.TodayAttended || notice.Tier0State == 1 || notice.Tier1State == 1 || notice.Tier2State == 1;
            if (claimable && !dismissed.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId))
                redDots.Add(new(Client110AttendanceEventPackets.DailyAttendanceEventId, 1));
        }

        if (activeEvents.Contains(Client110AttendanceEventPackets.HoneyTimeEventId) && catalog.HoneyTime313 is { } honeyCfg)
        {
            bool claimable = Client110AttendanceEventsRules.HasClaimableHoneyTime(state.HoneyTime313, honeyCfg);
            if (claimable && !dismissed.Contains(Client110AttendanceEventPackets.HoneyTimeEventId))
                redDots.Add(new(Client110AttendanceEventPackets.HoneyTimeEventId, 1));
        }

        if (activeEvents.Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId) && catalog.Weekly2208 is { } weeklyCfg)
        {
            var notice = ToWeekly2208Notice(state, weeklyCfg, now);
            if ((notice.CanAttend || notice.CanClaimSpecialReward) && !dismissed.Contains(Client110AttendanceEventPackets.WeeklyAttendanceEventId))
                redDots.Add(new(Client110AttendanceEventPackets.WeeklyAttendanceEventId, 1));
        }

        if (battlePass is not null && activeEvents.Contains(Client110AttendanceEventPackets.BattlePassCalendarEventId))
        {
            var ms = account.Premium.BattlePass.MissionState;
            bool hasCompletedMission = ms.Daily.Any(r => !r.Claimed && battlePass.Missions.TryGetValue(r.Id, out var m) && r.Progress >= m.Target)
                || ms.Weekly.Any(r => !r.Claimed && battlePass.Missions.TryGetValue(r.Id, out var m) && r.Progress >= m.Target)
                || ms.Season.Any(r => !r.Claimed && battlePass.Missions.TryGetValue(r.Id, out var m) && r.Progress >= m.Target);
            if (hasCompletedMission && !dismissed.Contains(Client110AttendanceEventPackets.BattlePassCalendarEventId))
                redDots.Add(new(Client110AttendanceEventPackets.BattlePassCalendarEventId, 1));
        }

        return Client110AttendanceEventPackets.EventCenterNotice2451(state.EventCenter.LastTabType, redDots, dismissed);
    }

    private static HashSet<ushort> GetActiveEventSet(
        Client110FestivalCatalog festival,
        Func<LocalBattlePassDefinition?>? battlePass,
        DateTimeOffset now)
    {
        var set = new HashSet<ushort>(festival.GetActiveEventIds());
        if (Client110FestivalItemsModule.ResolveActiveBattlePassEndsAt(battlePass, now) is > 0
            && LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, Client110FestivalItemsPackets.BattlePassEventId))
        {
            set.Add(Client110FestivalItemsPackets.BattlePassEventId);
            if (LocalContentPhaseRules.IsEventAllowed(festival.ContentPhase, Client110AttendanceEventPackets.BattlePassCalendarEventId))
                set.Add(Client110AttendanceEventPackets.BattlePassCalendarEventId);
        }
        return set;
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

    internal static async ValueTask TrySendMailAlarmAsync(RouteContext context, ushort sequence, CancellationToken token)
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

    private static KeyValuePair<RouteKey, IFrameHandler> GameRoute(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);
}
