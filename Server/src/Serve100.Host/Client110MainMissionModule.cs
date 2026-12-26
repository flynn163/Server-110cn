using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110MainMissionSupport(Client110MainMissionCatalog? Catalog)
{
    public static Client110MainMissionSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates,
        Client110FameCatalog fame, ILocalCollectBoxes? collectBoxes)
    {
        try
        {
            return new(Client110MainMissionResources.Load(pvf, templates) with
            {
                FameResolver = (account, assets) => fame.ComputeFame(account, account.Selected!, assets, collectBoxes),
                DailyStartFameResolver = (account, assets) => fame.ComputeFame(account, account.Selected!, assets with
                {
                    Weapons = assets.Weapons.Where(item => item.FrozenTemplate?.RentalWeapon != true).ToImmutableArray()
                }, collectBoxes)
            });
        }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal static class Client110MainMissionModule
{
    private sealed class LastProjection
    {
        public long Epoch;
        public ushort Character;
        public int Day;
        public byte[] Daily = [];
        public byte[] Weekly = [];
    }

    private static readonly ConditionalWeakTable<GameSession, LastProjection> Projections = new();

    public static IFrameHandler Handler(Client110MainMissionCatalog catalog, Client110ReturnCatalog? returnCatalog,
        ILocalQuestCatalog? quests = null, bool unlockSpecialChannelQuests = false)
        => LocalSessionProjectionGate.Serialize(new RequestHandler(catalog, returnCatalog, quests, unlockSpecialChannelQuests));

    public static IFrameHandler AfterAction(IFrameHandler inner, Client110MainMissionCatalog catalog)
        => new Activity(inner, catalog);

    private sealed class Activity(IFrameHandler inner, Client110MainMissionCatalog catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var snapshot = context.Session.Snapshot;
            var before = snapshot.Get<LocalAccountSnapshot>();
            var beforeChannel = snapshot.Get<LocalChannelState>();
            var result = await inner.HandleAsync(packet, context, token);
            var afterSnapshot = context.Session.Snapshot;
            var account = afterSnapshot.Get<LocalAccountSnapshot>();
            var channel = afterSnapshot.Get<LocalChannelState>();
            if (TryResolveChatOperation(packet, result) is { } operation && before?.Selected is { } sender &&
                account is not null && before.OwnerGuid == account.OwnerGuid && before.Epoch == account.Epoch && sender.Id == account.Selected?.Id)
            {
                var actor = new Client110MainMissionActor(before.OwnerGuid, before.Epoch, sender.Id,
                    beforeChannel?.SelectionGeneration ?? 0);
                return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                {
                    var effect = await context.Session.SubmitAsync(new Client110MainMissionCommand(packet.Sequence, operation, 0)
                    {
                        ChatActor = actor
                    }, token);
                    if (effect.Outcome is Client110MainMissionOutcome { Accepted: true, State: not null } state)
                        await SendProjectionAsync(packet, context, catalog, state, -1, false, token);
                    else
                        await ProjectAsync(packet, context, catalog, token);
                    return result;
                });
            }
            bool wasReady = Client110MainMissionRules.CanOperate(before, beforeChannel);
            bool isReady = Client110MainMissionRules.CanOperate(account, channel);
            if (isReady && account is { Selected: { } current } &&
                (!wasReady || before?.Selected?.Revision != current.Revision
                    || before.Selected?.Id != current.Id || LocalEntryModule.IsInitialTownProjection(result)
                    || packet.Opcode is 42 or 72
                    || packet.Opcode == 4 && NeedsDayUpdate(context.Session, account)))
                await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                {
                    await ProjectAsync(packet, context, catalog, token);
                    return result;
                });
            return result;
        }

        private static Client110MainMissionOperation? TryResolveChatOperation(WirePacket packet, RouteResult result)
        {
            if (packet.Opcode is not (LocalChatPackets.Opcode or LocalChatPackets.LinkedOpcode) || packet.Body.Length == 0)
                return null;
            return result.Outcome switch
            {
                "LocalGuildChatForwarded" or "Client110GuildChatDelivered" => Client110MainMissionOperation.AcceptedGuildChat,
                "LocalChatForwarded" or "Client110ChatDelivered" when packet.Body[0] == 3 => Client110MainMissionOperation.AcceptedNormalChat,
                "Client110LinkedChatDelivered" when packet.Body[0] == 6 => Client110MainMissionOperation.AcceptedGuildChat,
                "Client110LinkedChatDelivered" when packet.Body[0] == 3 => Client110MainMissionOperation.AcceptedNormalChat,
                _ => null
            };
        }
    }

    private static bool NeedsDayUpdate(GameSession session, LocalAccountSnapshot account)
        => !Projections.TryGetValue(session, out var previous) || previous.Character != account.Selected!.Id ||
            previous.Epoch != account.Epoch || previous.Day != Client110MainMissionRules.DayAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static async ValueTask ProjectAsync(WirePacket packet, RouteContext context,
        Client110MainMissionCatalog catalog, CancellationToken token, bool force = false)
    {
        var result = await context.Session.SubmitAsync(
            new Client110MainMissionCommand(packet.Sequence, Client110MainMissionOperation.Project, 0), token);
        if (result.Outcome is Client110MainMissionOutcome { Accepted: true, State: not null } projected)
            await SendProjectionAsync(packet, context, catalog, projected, -1, force, token);
    }

    private sealed class RequestHandler(Client110MainMissionCatalog catalog, Client110ReturnCatalog? returnCatalog,
        ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110MainMissionRequest request;
            try { request = Client110MainMissionPackets.Read(packet.Body); }
            catch (ProtocolException error)
            {
                await Ack(Client110MainMissionPackets.Reject());
                return new("Client110MainMissionRejected", error.Message);
            }
            if (request.Operation is < 1 or > 5)
            {
                await Ack(Client110MainMissionPackets.Reject());
                return new("Client110MainMissionRejected", "Unknown Main Mission operation");
            }

            var operation = (Client110MainMissionOperation)request.Operation;
            var result = await context.Session.SubmitAsync(new Client110MainMissionCommand(packet.Sequence, operation, request.Target), token);
            if (result.Outcome is not Client110MainMissionOutcome outcome)
                throw new ProtocolException("Main Mission owner did not produce a native request outcome");
            // Application code 4 clears the native pending operation without a mismatched localized dialog.
            await Ack(Client110MainMissionPackets.Ack(request.Operation, outcome.Accepted ? 0 : 4));
            if (!outcome.Accepted)
            {
                await ProjectAsync(packet, context, catalog, token, force: true);
                return new("Client110MainMissionRejected", outcome.Reason);
            }
            if (outcome.Assets is { } assets && outcome.Before is { } before && !LocalItemRules.SameAssets(before, assets))
            {
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, before, assets, token);
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, before, assets, token);
                if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } cargo)
                    await Client110FestivalItemsModule.SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode,
                        packet.Sequence, cargo, token);
            }
            await SendProjectionAsync(packet, context, catalog, outcome,
                operation == Client110MainMissionOperation.Reroll ? request.Target : -1, true, token);
            if (outcome.MailDelivered)
                await Client110AttendanceEventsModule.TrySendMailAlarmAsync(context, packet.Sequence, token);
            if (returnCatalog is not null && operation is Client110MainMissionOperation.DailyClaim or Client110MainMissionOperation.WeeklyClaim)
                await Client110ReturnModule.ProjectAsync(packet, context, returnCatalog, token);
            if (operation is Client110MainMissionOperation.DailyClaim or Client110MainMissionOperation.WeeklyClaim)
                await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                    context, packet.Sequence, quests, LocalQuestsRules.IsClient110MainMissionQuest, token, unlockSpecialChannelQuests);
            return new("Client110MainMissionApplied");

            ValueTask Ack(byte[] body) => Client110FestivalItemsModule.SendAckAsync(context,
                Client110MainMissionPackets.Command, packet.Sequence, body, token);
        }
    }

    private static async ValueTask SendProjectionAsync(WirePacket packet, RouteContext context, Client110MainMissionCatalog catalog,
        Client110MainMissionOutcome outcome, int changedSlot, bool force, CancellationToken token)
    {
        if (outcome.State is not { } state || outcome.Account.Selected is not { } character) return;
        var previous = Projections.GetOrCreateValue(context.Session);
        bool fresh = previous.Epoch != outcome.Account.Epoch || previous.Character != character.Id;
        var points = catalog.DailyTiers.SingleOrDefault(tier => tier.Id == state.DailyTier)?.Rewards.Keys.ToArray() ?? [];
        byte Claimed(int index) => points.Length > index && state.DailyMilestones.Contains(points[index]) ? (byte)1 : (byte)0;
        var daily = Client110MainMissionPackets.Daily(state.Rest, state.Changes, state.DailyPoints, state.DailyTier,
            Claimed(0), Claimed(1), changedSlot, View(state.Daily));
        var weekly = Client110MainMissionPackets.Weekly(state.WeeklyPoints, state.WeeklyTier,
            !state.WeeklyMilestones.IsEmpty, View(state.Weekly));
        if (!fresh && previous.Day != 0 && previous.Day != state.Day)
            await Notice(Client110MainMissionPackets.ResetDailyNotice, []);
        if (force || fresh || !daily.AsSpan().SequenceEqual(previous.Daily))
            await Notice(Client110MainMissionPackets.DailyNotice, daily);
        if (force || fresh || !weekly.AsSpan().SequenceEqual(previous.Weekly))
            await Notice(Client110MainMissionPackets.WeeklyNotice, weekly);
        previous.Daily = daily;
        previous.Weekly = weekly;
        previous.Epoch = outcome.Account.Epoch;
        previous.Character = character.Id;
        previous.Day = state.Day;

        static Client110MainMissionView[] View(IEnumerable<Client110MainMissionRow> rows)
            => rows.Select(row => new Client110MainMissionView(row.Slot, row.Id, row.Progress, row.Claimed, row.RestBonus)).ToArray();

        ValueTask Notice(ushort opcode, byte[] body)
            => Client110FestivalItemsModule.SendNoticeAsync(context, opcode, packet.Sequence, body, token);
    }
}
