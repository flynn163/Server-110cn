using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN C549 (ENUM_CMDPACKET_CARGO_TRANSPORT_ITEM) Host module.
/// Reuses <see cref="LocalCargoTransportExecutor"/> and emits 10B ACK549 before 188B N13 container refreshes,
/// preserving the 110CN consumer ordering invariant (DNF.exe RVA 0x40f2ac0).
/// </summary>
public static class Client110CargoTransportModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(Action<IEnumerable<uint>>? prepare = null)
    {
        yield return new(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110CargoTransportPackets.Opcode),
            BuildCommandHandler(prepare));
    }

    public static IFrameHandler BuildCommandHandler(Action<IEnumerable<uint>>? prepare = null)
        => new Handler(prepare, () => DateTimeOffset.UtcNow);

    internal static IFrameHandler BuildCommandHandler(Action<IEnumerable<uint>>? prepare, Func<DateTimeOffset> clock)
        => new Handler(prepare, clock);

    private sealed class Handler(Action<IEnumerable<uint>>? prepare, Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110CargoTransportRequest request;
            try
            {
                request = Client110CargoTransportPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, packet.Sequence, Client110CargoTransportPackets.Rejected(7), token);
                await context.RecordResultAsync("Client110CargoTransportRejected", ex.Message);
                return new("Client110CargoTransportRejected", ex.Message);
            }

            if (prepare is not null && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } held)
            {
                var ids = LocalItemRules.All(held)
                    .Where(row => row.Location == 0 && (row.Slot == request.StoneSlot || row.Slot == request.EquipmentSlot))
                    .Select(row => row.Template.TemplateId)
                    .Distinct()
                    .ToArray();
                try
                {
                    prepare(ids);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    await context.RecordResultAsync("Client110CargoTransportPreparationRejected", ex.Message);
                    await SendAckAsync(context, packet.Sequence, Client110CargoTransportPackets.Rejected(7), token);
                    return new("Client110CargoTransportRejected", ex.Message);
                }
            }

            var effect = await context.Session.SubmitAsync(
                new LocalCargoTransportCommand(
                    packet.Sequence,
                    request.StoneSlot,
                    request.EquipmentSlot,
                    request.Creature,
                    request.CharacterSlot)
                {
                    Mode = request.Mode
                },
                token);

            var result = effect.Outcome as LocalCargoTransportOutcome
                ?? throw new ProtocolException("110CN cargo transport owner omitted outcome");
            if (result.Result == LocalCargoTransportStatus.LeaseLost)
                throw new ProtocolException("110CN cargo transport owner is retired");

            bool success = result.Result is LocalCargoTransportStatus.Transferred or LocalCargoTransportStatus.Replay;
            // Native 110CN ACK549 consumer (0x40f2ac0, reason=0) looks up list0[equipmentSlot] & list0[stoneSlot],
            // zeros [item+0x74] and [item+0x97], moves the equipment locally to list12[destinationSlot],
            // and updates/deletes list0[stoneSlot]. Always send ACK549 BEFORE any 188B N13 refresh.
            if (success)
            {
                var replay = result.Replay ?? throw new ProtocolException("110CN cargo transport omitted committed result");
                await SendAckAsync(
                    context,
                    packet.Sequence,
                    Client110CargoTransportPackets.Accepted(
                        request.StoneSlot,
                        request.EquipmentSlot,
                        replay.Remaining,
                        replay.DestinationSlot,
                        request.Mode == 2 ? (byte)2 : (byte)0),
                    token);

                if (request.Mode == 2 || result.Result == LocalCargoTransportStatus.Replay)
                {
                    var assets = result.Assets ?? throw new ProtocolException("110CN cargo transport omitted committed assets");
                    await SendOrdinaryBag188Async(context, packet.Sequence, assets, token);
                    if (request.Mode == 2 && assets.PersonalCargoCapacity > 0)
                        await SendCargo188Async(context, packet.Sequence, assets, 2, token);
                    if (assets.AccountCargoCapacity > 0)
                        await SendCargo188Async(context, packet.Sequence, assets, 12, token);
                    if (request.Mode == 2)
                        await SendCommonInventory188Async(context, packet.Sequence, assets, token);
                }
                else if (result.Assets is { AccountCargoCapacity: > 0 } assets)
                {
                    // Restore authoritative 188B equipment core + 35B 110CN extension in list12 after reason=0 local move.
                    await SendCargo188Async(context, packet.Sequence, assets, 12, token);
                }
            }
            else
            {
                await SendAckAsync(context, packet.Sequence, Client110CargoTransportPackets.Rejected(result.Error), token);
            }

            if (request.Mode == 0 && result.Account.Selected?.Gameplay.CargoTransportUses is { Count: > 0 } uses
                && (success || (result.Result == LocalCargoTransportStatus.Rejected && result.Assets is { } current
                    && LocalItemRules.All(current).Any(row => row.Location == 0 && row.Slot == request.StoneSlot
                        && uses.ContainsKey(row.Template.TemplateId)))))
                await Client110ItemUsage.SendAsync(context, packet.Sequence, result.Account, clock(), false, token);

            await context.RecordResultAsync("Client110CargoTransport" + result.Result, JsonSerializer.Serialize(new
            {
                request.StoneSlot,
                request.EquipmentSlot,
                request.Mode,
                request.CharacterSlot,
                result.Reason,
                Revision = result.Assets?.Revision
            }));
            return new("Client110CargoTransport" + result.Result, result.Reason);
        }
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, Client110CargoTransportPackets.Opcode, sequence, body),
            token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body),
            token);

    private static ValueTask SendOrdinaryBag188Async(RouteContext context, ushort sequence, LocalAssetsSnapshot assets, CancellationToken token)
    {
        ushort expansion = assets.BagExpansion is 0 or 8 or 16 or 24 ? assets.BagExpansion : (ushort)0;
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        uint gold = (uint)Math.Clamp(assets.Gold, 0L, int.MaxValue);
        uint coin = (uint)Math.Clamp(assets.Coin, 0L, uint.MaxValue);
        byte[] body = Client110AssetsPackets.OrdinaryBag(gold, coin, items, expansion);
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence, body, token);
    }

    private static ValueTask SendCargo188Async(RouteContext context, ushort sequence, LocalAssetsSnapshot assets, byte list, CancellationToken token)
    {
        ushort capacity = list == 12 ? assets.AccountCargoCapacity : assets.PersonalCargoCapacity;
        uint gold = list == 12 ? (uint)Math.Clamp(assets.AccountCargoGold, 0L, int.MaxValue) : 0u;
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == list && row.Slot < capacity)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        byte[] body = Client110AssetsPackets.Cargo(list, capacity, items, gold);
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence, body, token);
    }

    private static ValueTask SendCommonInventory188Async(RouteContext context, ushort sequence, LocalAssetsSnapshot assets, CancellationToken token)
    {
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == LocalItemRules.CommonInventoryLocation)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        byte[] body = Client110MallGiftPackets.PublicCargo188(items);
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence, body, token);
    }
}
