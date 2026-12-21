using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record LocalAradGabrielSupport(LocalAradGabrielCatalog? Catalog)
{
    public static LocalAradGabrielSupport Load(PvfResourceProvider pvf)
    {
        try { return new(LocalAradGabrielResources.Load(pvf)); }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal sealed class LocalAradGabrielModule(Client110AccountFlagCatalog? flagCatalog = null) : IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(Client110AccountFlagCatalog? flagCatalog = null)
    {
        var handler = LocalSessionProjectionGate.Serialize(new LocalAradGabrielModule(flagCatalog));
        yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAradGabrielPackets.BuyOpcode), handler);
        yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAradGabrielPackets.CloseOpcode), handler);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        ValueTask Send(byte kind, ushort op, byte[] body)
            => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, kind, op, packet.Sequence, body), token);

        if (packet.Opcode == LocalAradGabrielPackets.CloseOpcode)
        {
            try { LocalAradGabrielPackets.ReadClose(packet.Body); }
            catch (ProtocolException ex)
            {
                await Send(1, packet.Opcode, LocalAdventurePackets.Rejected(3));
                return new("LocalAradGabrielRejected", ex.Message);
            }

            var closeEffect = await context.Session.SubmitAsync(new LocalAradGabrielCloseCommand(), token);
            var closeOutcome = closeEffect.Outcome as LocalAradGabrielOutcome;
            if (closeOutcome is null || closeOutcome.Error != 0)
            {
                await Send(1, packet.Opcode, LocalAdventurePackets.Rejected(closeOutcome?.Error ?? 3));
                return new("LocalAradGabrielRejected", closeOutcome?.Reason ?? "CloseFailed");
            }

            await SendNoticeAsync(context, packet.Sequence, closeOutcome.State, closeOutcome.Now, token);
            await Send(1, packet.Opcode, [1]);
            return new("LocalAradGabrielClosed");
        }

        uint itemId;
        try { itemId = LocalAradGabrielPackets.ReadBuy(packet.Body); }
        catch (ProtocolException ex)
        {
            await Send(1, packet.Opcode, LocalAdventurePackets.Rejected(3));
            return new("LocalAradGabrielRejected", ex.Message);
        }

        var effect = await context.Session.SubmitAsync(new LocalAradGabrielBuyCommand(itemId), token);
        if (effect.Outcome is not LocalAradGabrielOutcome outcome)
        {
            await Send(1, packet.Opcode, LocalAdventurePackets.Rejected(3));
            return new("LocalAradGabrielRejected", "MissingOutcome");
        }
        if (outcome.Error != 0)
        {
            if (outcome.Error == 19 && context.Client110Bridge)
                await SyncAfterOpenAsync(context, packet.Sequence, token);
            await Send(1, packet.Opcode, LocalAdventurePackets.Rejected(outcome.Error));
            return new("LocalAradGabrielRejected", outcome.Reason ?? outcome.Error.ToString());
        }

        if (outcome.BeforeAssets is not null && outcome.Assets is not null && context.Client110Bridge)
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
        if (outcome.Account is not null && context.Client110Bridge)
            await Send(0, LocalAdventurePackets.ProfileNotice,
                Client110AccountFlagModule.BuildProfile110(outcome.Account, ack: false, flagCatalog, outcome.Now, mode: 1));
        await SendNoticeAsync(context, packet.Sequence, outcome.State, outcome.Now, token);
        await Send(1, packet.Opcode, [1]);
        return new("LocalAradGabrielPurchased", $"item={itemId}");
    }

    public static async ValueTask SyncAfterOpenAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        if (!context.Client110Bridge) return;
        var effect = await context.Session.SubmitAsync(new LocalAradGabrielSyncCommand(), token);
        if (effect.Outcome is LocalAradGabrielOutcome { Error: 0 } outcome)
            await SendNoticeAsync(context, sequence, outcome.State, outcome.Now, token);
    }

    public static async ValueTask TryTriggerAfterClearAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        if (!context.Client110Bridge) return;
        var effect = await context.Session.SubmitAsync(new LocalAradGabrielTriggerCommand(), token);
        if (effect.Outcome is LocalAradGabrielOutcome { Error: 0, Triggered: true } outcome)
            await SendNoticeAsync(context, sequence, outcome.State, outcome.Now, token);
    }

    public static ValueTask SendNoticeAsync(RouteContext context, ushort sequence, LocalAradGabrielState state, DateTimeOffset now, CancellationToken token)
    {
        var items = state.IsOpen
            // Native 110CN 0x142a88180 compares [ShopItem+0x0C] (wire field #2) < [AdventureMgr+0x488] (buy limit).
            // Sending stock=1 instead of boughtCount=0 makes the client treat every active offer as sold out
            // and immediately auto-send C1804 (GABRIEL_CLOSE) on Adventure Club open.
            ? state.SafeItems.Select(row => new LocalAradGabrielWireOffer(row.ItemId, 0u, row.Price)).ToArray()
            : [];
        uint dailyOpens = state.DailyOpens > 0 ? checked((uint)state.DailyOpens) : 0u;
        byte[] body = LocalAradGabrielPackets.Notice(state.IsOpen, dailyOpens, items);
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalAradGabrielPackets.NoticeOpcode, sequence, body), token);
    }
}
