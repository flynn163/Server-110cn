using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record Client110ExchangePaymentItemSupport(Client110ExchangePaymentItemCatalog? Catalog)
{
    public static Client110ExchangePaymentItemSupport Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        try
        {
            return new(Client110ExchangePaymentItemResourceCatalog.Load(pvf, templates));
        }
        catch (FileNotFoundException)
        {
            return new(Catalog: null);
        }
    }
}

public static class Client110ExchangePaymentItemModule
{
    public static IFrameHandler CommandHandler()
        => LocalSessionProjectionGate.Serialize(new Handler());

    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110ExchangePaymentItemRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadExchangePaymentItem110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110FestivalItemsPackets.ExchangePaymentItemOpcode,
                    packet.Sequence,
                    Client110FestivalItemsPackets.ExchangePaymentItemRejected3(),
                    token);
                await context.RecordResultAsync("Client110ExchangePaymentItemRejected", ex.Message);
                return new("Client110ExchangePaymentItemRejected", ex.Message);
            }

            var slots = request.Slots
                .Select(s => new Client110ExchangePaymentItemSlot(s.Slot, s.Count))
                .ToImmutableArray();
            var effect = await context.Session.SubmitAsync(
                new Client110ExchangePaymentItemCommand(packet.Sequence, slots)
                {
                    NativeRequestPosition = context.NativeRequestPosition,
                    NativeRequestIsNew = context.NativeRequestIsNew
                },
                token);
            var outcome = effect.Outcome as Client110ExchangePaymentItemOutcome
                ?? throw new ProtocolException("Exchange payment item owner omitted its command outcome");

            await context.RecordResultAsync("Client110ExchangePaymentItem" + outcome.Status, JsonSerializer.Serialize(new
            {
                SlotCount = slots.Length,
                outcome.TotalRewardCount,
                outcome.ErrorCode,
                outcome.Reason
            }));

            if (!outcome.Accepted)
            {
                ushort errorCode = outcome.ErrorCode == 0
                    ? Client110ExchangePaymentItemRules.DefaultErrorCode
                    : outcome.ErrorCode;
                await Client110FestivalItemsModule.SendAckAsync(
                    context,
                    Client110FestivalItemsPackets.ExchangePaymentItemOpcode,
                    packet.Sequence,
                    Client110FestivalItemsPackets.ExchangePaymentItemRejected3(errorCode),
                    token);
                return new("Client110ExchangePaymentItemRejected", outcome.Reason);
            }

            await Client110FestivalItemsModule.SendAckAsync(
                context,
                Client110FestivalItemsPackets.ExchangePaymentItemOpcode,
                packet.Sequence,
                Client110FestivalItemsPackets.ExchangePaymentItemAccepted5(outcome.TotalRewardCount),
                token);

            if (outcome.Before is { } before && outcome.Assets is { } after)
            {
                await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(
                    context, packet.Sequence, before, after, token);
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(
                    context, packet.Sequence, before, after, token, force: true);
            }

            return new("Client110ExchangePaymentItemApplied", null);
        }
    }
}
