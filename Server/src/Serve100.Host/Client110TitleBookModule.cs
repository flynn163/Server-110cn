using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Title Book module (C404 put, C405 get/equip, N344 5-category sync, C415 inspect peer, C560 animation).
/// </summary>
public sealed class Client110TitleBookModule
{
    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes() => Routes(new());

    internal IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(Client110SocialModule.TownAudience audience)
    {
        yield return Route(Client110TitleBookPackets.CloneOpcode, new CloneHandler(audience));
        yield return Route(Client110TitleBookPackets.PutOpcode, new PutHandler());
        yield return Route(Client110TitleBookPackets.GetOpcode, new GetHandler(audience));
        yield return Route(Client110TitleBookPackets.OtherUserListOpcode, new OtherUserListHandler());
    }

    public static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        CancellationToken token)
    {
        var book = character.Gameplay.TitleBook ?? LocalTitleBookState.Empty;
        await SendAllCategoriesAsync(context, sequence, isOtherUser: false, peerId: 0, book, token);
    }

    private static async ValueTask SendAllCategoriesAsync(
        RouteContext context,
        ushort sequence,
        bool isOtherUser,
        ushort peerId,
        LocalTitleBookState book,
        CancellationToken token)
    {
        for (byte cat = 0; cat < LocalTitleBookRules.CategoryCount; cat++)
        {
            var items = book.Entries.IsDefaultOrEmpty
                ? Array.Empty<Client110TitleBookWireItem>()
                : book.Entries
                    .Where(e => e.Category == cat)
                    .OrderBy(e => e.Slot)
                    .Select(ToWireItem)
                    .ToArray();
            byte[] body = Client110TitleBookPackets.ListNotice(isOtherUser, peerId, cat, items);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                Client110TitleBookPackets.ListNoticeOpcode, sequence, body), token);
        }
    }

    internal static Client110TitleBookWireItem ToWireItem(LocalTitleBookEntry entry)
    {
        var item = entry.Item;
        var attr = item.Attributes;
        byte upgradeAndAmp = (byte)((attr.Reinforcement & 0x1F) | ((attr.VisibleAmplificationType & 0x07) << 5));
        byte sealFlag = attr.Binding == 1 ? (byte)1 : (byte)0;
        ushort tableId = attr.TitleEnchant?.TableId ?? 0;
        ushort optionId = attr.TitleEnchant?.OptionId ?? 0;
        uint expireTime = attr.ExpiresAt is { } exp && exp > 0
            ? (uint)Math.Min(exp, uint.MaxValue)
            : uint.MaxValue;
        return new Client110TitleBookWireItem(
            entry.Slot,
            item.Template.TemplateId,
            attr.QualitySeed,
            upgradeAndAmp,
            attr.Durability,
            sealFlag,
            attr.Enchantment,
            attr.VisibleAmplificationValue,
            tableId,
            optionId,
            expireTime);
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private sealed class CloneHandler(Client110SocialModule.TownAudience audience) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalTitleBookOutcome? outcome = null;
            if (context.Client110Bridge && Client110TitleBookPackets.TryReadClone(packet.Body, out var id))
            {
                var result = await context.Session.SubmitAsync(new LocalCloneTitleCommand(id), token);
                outcome = result.Outcome as LocalTitleBookOutcome;
            }
            if (outcome?.Result == LocalTitleBookStatus.LeaseLost)
                throw new ProtocolException("Title-book owner lease lost");

            if (outcome is { Result: LocalTitleBookStatus.Applied, Account.Selected: { } character })
            {
                await Client110SkinStorageModule.BroadcastAppearanceNowAsync(
                    context, packet.Sequence, context.Session.Snapshot, audience, token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence,
                    Client110TitleBookPackets.CloneAccepted(character.Gameplay.CloneTitleId)), token);
                return new("Client110CloneTitleChanged");
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence,
                Client110TitleBookPackets.CloneRejected()), token);
            return new("Client110CloneTitleRejected", outcome?.Reason);
        }
    }

    private sealed class PutHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110PreferencePackets.ReadTitleBookPut(packet.Body);
            var effect = await context.Session.SubmitAsync(
                new LocalTitleBookPutCommand(req.InvenType, req.InvenSlot, req.ItemId, req.TitleBookCategory, req.TitleBookSlot),
                token);
            if (effect.Outcome is not LocalTitleBookOutcome outcome)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110TitleBookPackets.PutOpcode, packet.Sequence,
                    Client110TitleBookPackets.PutRejected(2, req.InvenType, req.TitleBookCategory)), token);
                await context.RecordResultAsync("Client110TitleBookPutRejected", "unexpected-outcome");
                return new("Client110TitleBookPutRejected", "unexpected-outcome");
            }

            if (outcome.Result == LocalTitleBookStatus.LeaseLost)
                throw new ProtocolException("Title-book owner lease lost");

            if (outcome.Result == LocalTitleBookStatus.Applied)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110TitleBookPackets.PutOpcode, packet.Sequence,
                    Client110TitleBookPackets.PutAccepted(req.InvenType, req.InvenSlot, req.TitleBookCategory, req.TitleBookSlot)), token);
                string ok = $"inven={req.InvenType}; slot={req.InvenSlot}; cat={req.TitleBookCategory}; bookSlot={req.TitleBookSlot}";
                await context.RecordResultAsync("Client110TitleBookPutApplied", ok);
                return new("Client110TitleBookPutApplied", ok);
            }

            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110TitleBookPackets.PutOpcode, packet.Sequence,
                Client110TitleBookPackets.PutRejected(outcome.ErrorCode == 0 ? (ushort)2 : outcome.ErrorCode, req.InvenType, req.TitleBookCategory)), token);
            await context.RecordResultAsync("Client110TitleBookPutRejected", outcome.Reason);
            return new("Client110TitleBookPutRejected", outcome.Reason);
        }
    }

    private sealed class GetHandler(Client110SocialModule.TownAudience audience) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint previousClone = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.CloneTitleId ?? 0;
            var req = Client110TitleBookPackets.ReadGet(packet.Body);
            var effect = await context.Session.SubmitAsync(
                new LocalTitleBookGetCommand(req.DstContainerType, req.DstSlot, req.ItemId, req.TitleBookCategory, req.TitleBookSlot),
                token);
            if (effect.Outcome is not LocalTitleBookOutcome outcome)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110TitleBookPackets.GetOpcode, packet.Sequence,
                    Client110TitleBookPackets.GetRejected(2, req.DstContainerType, req.TitleBookCategory)), token);
                await context.RecordResultAsync("Client110TitleBookGetRejected", "unexpected-outcome");
                return new("Client110TitleBookGetRejected", "unexpected-outcome");
            }

            if (outcome.Result == LocalTitleBookStatus.LeaseLost)
                throw new ProtocolException("Title-book owner lease lost");

            if (outcome.Result == LocalTitleBookStatus.Applied)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110TitleBookPackets.GetOpcode, packet.Sequence,
                    Client110TitleBookPackets.GetAccepted(req.DstContainerType, outcome.ResolvedDstSlot, req.TitleBookCategory, req.TitleBookSlot)), token);
                // If direct-equipping displaced an already-worn title to the bag, sync the displaced bag slot via 188B N14.
                if (outcome.SwappedBagSlot != ushort.MaxValue && outcome.Assets is { } assets)
                {
                    var displaced = LocalItemRules.All(assets).SingleOrDefault(r => r.Location == 0 && r.Slot == outcome.SwappedBagSlot);
                    if (displaced is not null)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                            14, packet.Sequence,
                            Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(displaced)])), token);
                    }
                }
                if (previousClone != 0 && outcome.Account.Selected?.Gameplay.CloneTitleId == 0 && context.Client110Bridge)
                    await Client110SkinStorageModule.BroadcastAppearanceNowAsync(
                        context, packet.Sequence, context.Session.Snapshot, audience, token);
                string ok = $"dst={req.DstContainerType}; dstSlot={req.DstSlot}; cat={req.TitleBookCategory}; bookSlot={req.TitleBookSlot}";
                await context.RecordResultAsync("Client110TitleBookGetApplied", ok);
                return new("Client110TitleBookGetApplied", ok);
            }

            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110TitleBookPackets.GetOpcode, packet.Sequence,
                Client110TitleBookPackets.GetRejected(outcome.ErrorCode == 0 ? (ushort)2 : outcome.ErrorCode, req.DstContainerType, req.TitleBookCategory)), token);
            await context.RecordResultAsync("Client110TitleBookGetRejected", outcome.Reason);
            return new("Client110TitleBookGetRejected", outcome.Reason);
        }
    }

    private sealed class OtherUserListHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort peerId = Client110TitleBookPackets.ReadOtherUserList(packet.Body);
            var online = context.Players?.CurrentPlayers() ?? [];
            var target = online.FirstOrDefault(p => p.Identity.Uid == peerId && p.Account.Selected is not null);
            if (target?.Account.Selected is { } selected)
            {
                var book = selected.Gameplay.TitleBook ?? LocalTitleBookState.Empty;
                await SendAllCategoriesAsync(context, packet.Sequence, isOtherUser: true, peerId: peerId, book, token);
                string detail = $"peer={peerId}; entries={book.Entries.Length}";
                await context.RecordResultAsync("Client110OtherTitleBookProjected", detail);
                return new("Client110OtherTitleBookProjected", detail);
            }
            await context.RecordResultAsync("Client110OtherTitleBookMissing", $"peer={peerId}");
            return new("Client110OtherTitleBookMissing", $"peer={peerId}");
        }
    }
}
