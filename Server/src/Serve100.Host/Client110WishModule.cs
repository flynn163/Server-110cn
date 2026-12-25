using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 史诗祈愿模块：处理 C1346 (UPDATE_WISH_ITEM) 并在入城/保存时推送 N1280 (WISH_ITEM_INFO) 与 ACK1346。
/// </summary>
public static class Client110WishModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110WishPackets.UpdateWishOpcode),
            new UpdateWishHandler());
    }

    public static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        CancellationToken token)
    {
        byte[] notice = BuildWishInfoNotice(character);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110WishPackets.WishInfoNoticeOpcode, sequence, notice), token);
    }

    internal static byte[] BuildWishInfoNotice(LocalCharacter character)
        => Client110WishPackets.WishInfoNotice(
            LocalEpicWishRules.ReadTab(character.Gameplay, 0),
            LocalEpicWishRules.ReadTab(character.Gameplay, 1));

    private sealed class UpdateWishHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!Client110WishPackets.TryReadUpdateWish(packet.Body, out byte tabType, out var itemIds))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110WishPackets.UpdateWishOpcode, packet.Sequence, Client110WishPackets.UpdateWishRejected()), token);
                return new("Client110EpicWishRejected", "Malformed C1346 payload");
            }

            var effect = await context.Session.SubmitAsync(new LocalEpicWishUpdateCommand(tabType, itemIds), token);
            if (effect.Outcome is not LocalEpicWishOutcome outcome)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110WishPackets.UpdateWishOpcode, packet.Sequence, Client110WishPackets.UpdateWishRejected()), token);
                return new("Client110EpicWishRejected", "No epic wish outcome");
            }

            if (outcome.Result == LocalEpicWishStatus.LeaseLost)
                throw new ProtocolException("Epic wish owner lease lost");

            if (outcome.Result == LocalEpicWishStatus.Applied && outcome.Account.Selected is { } selected)
            {
                await ProjectEntryAsync(context, packet.Sequence, selected, token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110WishPackets.UpdateWishOpcode, packet.Sequence, Client110WishPackets.UpdateWishAccepted()), token);
                return new("Client110EpicWishUpdated");
            }

            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110WishPackets.UpdateWishOpcode, packet.Sequence, Client110WishPackets.UpdateWishRejected()), token);
            return new("Client110EpicWishRejected", outcome.Reason);
        }
    }
}
