using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110MallGiftModule
{
    private sealed class AccountCargoUpgradeHandler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try
            {
                LocalAccountCargoPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, LocalCommercePackets.Rejected(4), token);
                return new("Client110AccountCargoRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalAccountCargoUpgradeCommand(packet.Sequence, opcode == Client110MallGiftPackets.AccountCargoOpenOpcode), token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Account cargo upgrade owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Account cargo upgrade owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendAckAsync(context, opcode, packet.Sequence, LocalCommercePackets.Rejected(outcome.Error), token);
                return new("Client110AccountCargo" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Account cargo upgrade omitted its committed assets");
            await SendAckAsync(context, opcode, packet.Sequence, LocalAccountCargoPackets.Accepted(), token);
            await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CargoPacket110(assets, 12), token);
            return new("Client110AccountCargo" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class AccountCargoGoldHandler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint amount;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(opcode, packet.Body, 4);
                amount = LocalAccountCargoPackets.ReadGold(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, LocalCommercePackets.Rejected(10), token);
                return new("Client110AccountCargoGoldRejected", ex.Message);
            }

            bool deposit = opcode == Client110MallGiftPackets.AccountCargoDepositOpcode;
            var effect = await context.Session.SubmitAsync(new LocalAccountCargoGoldCommand(packet.Sequence, deposit, amount), token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Account cargo gold owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Account cargo gold owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                ushort error = outcome.Result == LocalCommerceStatus.PersistenceFailure ? (ushort)10 : outcome.Error;
                await SendAckAsync(context, opcode, packet.Sequence, LocalCommercePackets.Rejected(error), token);
                return new("Client110AccountCargoGold" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Account cargo gold omitted its committed assets");
            await SendAckAsync(context, opcode, packet.Sequence,
                LocalAccountCargoPackets.GoldTransferred(outcome.Result == LocalCommerceStatus.Replayed ? 0u : amount), token);
            await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CargoPacket110(assets, 12), token);
            return new("Client110AccountCargoGold" + outcome.Result, outcome.Reason);
        }
    }

    // Native 110CN DNF.exe sends C2S 217 (0xD9) exclusively from 0x14591e08c / 0x1445ce1f8
    // as PACKET_ERROR_REPORT (U8 errClass + U16 errOpcode) whenever an S2C reader underflows.
    // There is no ACK 217 handler in 110CN (equipment repair uses C23). Never deduct gold or
    // emit fabricated ACK 217 / N13 / N14 replies; record full diagnostic context instead.
    private sealed class PacketErrorReportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ReadOnlySpan<byte> payload = packet.Body;
            try
            {
                payload = Client110MallGiftPackets.TrimFixedC2SPadding(217, packet.Body, 3);
            }
            catch (ProtocolException)
            {
                // Preserve unexpected raw body for diagnostics rather than rejecting.
            }

            byte? errorClass = payload.Length >= 3 ? payload[0] : null;
            ushort? errorOpcode = payload.Length >= 3 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(1, 2)) : null;

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var dungeon = context.Session.Snapshot.Get<LocalDungeonState>();
            var recent = context.RecentOutboundFrames?.Invoke();
            var recentSummaries = recent is null || recent.Count == 0
                ? null
                : recent.Select(f => new
                {
                    f.Class,
                    f.Opcode,
                    f.PlainLength,
                    f.WireLength,
                    f.Compressed
                }).ToArray();

            string detailJson = JsonSerializer.Serialize(new
            {
                ErrorClass = errorClass,
                ErrorOpcode = errorOpcode,
                RawHex = Convert.ToHexString(packet.Body),
                Character = account?.Selected?.Id,
                Revision = account?.Selected?.Revision,
                Dungeon = dungeon?.Definition?.Id,
                Map = dungeon?.Room?.MapId,
                RoomX = dungeon?.Room?.X,
                RoomY = dungeon?.Room?.Y,
                RecentS2C = recentSummaries
            });
            string summary = errorClass is not null && errorOpcode is not null
                ? $"class={errorClass.Value}; opcode={errorOpcode.Value}"
                : $"len={packet.Body.Length}";

            await context.RecordResultAsync("Client110PacketErrorObserved", detailJson);
            return new("Client110PacketErrorObserved", summary);
        }
    }

    private sealed class MagicSealHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalMagicSealRequest unseal;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(393, packet.Body, 4);
                unseal = LocalMagicSealPackets.ReadUnseal(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, 393, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                return new("Client110MagicSealRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalMagicSealCommand(packet.Sequence, unseal.EquipmentSlot, unseal.ScrollSlot), token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Magic seal owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Magic seal owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendAckAsync(context, 393, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                return new("Client110MagicSeal" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Magic seal omitted its committed assets");
            var changed = LocalItemRules.All(assets).SingleOrDefault(r => r.Location == 0 && r.Slot == unseal.EquipmentSlot);
            if (changed is not null)
            {
                await SendNoticeAsync(context, 14, packet.Sequence,
                    Client110DungeonModule.BuildBagUpdateN14(checked((uint)assets.Gold), [LocalAssetsModule.ItemView(changed)]), token);
            }
            else
            {
                await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            }
            await SendAckAsync(context, 393, packet.Sequence, [1], token);
            return new("Client110MagicSeal" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class MagicSealChangeHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalMagicSealChangeRequest change;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(429, packet.Body, 6);
                change = LocalMagicSealPackets.ReadChange(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, 429, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                return new("Client110MagicSealChangeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalMagicSealChangeCommand(packet.Sequence, change.EquipmentSlot, change.OptionIndex), token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Magic seal change owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Magic seal change owner is retired");
            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendAckAsync(context, 429, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                return new("Client110MagicSealChange" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Magic seal change omitted its committed assets");
            var changed = LocalItemRules.All(assets).SingleOrDefault(r => r.Location == 0 && r.Slot == change.EquipmentSlot);
            if (changed is not null)
            {
                await SendNoticeAsync(context, 14, packet.Sequence,
                    Client110DungeonModule.BuildBagUpdateN14(checked((uint)assets.Gold), [LocalAssetsModule.ItemView(changed)]), token);
            }
            else
            {
                await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            }
            await SendAckAsync(context, 429, packet.Sequence, [1], token);
            return new("Client110MagicSealChange" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class ContainerCouponHandler(bool cargo) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort opcode = cargo
                ? Client110MallGiftPackets.ContainerCargoCouponOpcode
                : Client110MallGiftPackets.ContainerBagCouponOpcode;
            ushort slot;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(opcode, packet.Body, 2);
                slot = LocalContainerCouponPackets.Read(trimmed);
            }
            catch (ProtocolException ex)
            {
                if (cargo)
                    await SendAckAsync(context, opcode, packet.Sequence, LocalContainerCouponPackets.CargoResult(false), token);
                return new("Client110ContainerCouponRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalContainerCouponCommand(packet.Sequence, slot, cargo), token);
            var outcome = effect.Outcome as LocalContainerCouponOutcome
                ?? throw new ProtocolException("Container coupon owner omitted its outcome");
            if (outcome.Result == LocalContainerCouponStatus.LeaseLost)
                throw new ProtocolException("Container coupon lease lost");

            if (cargo)
            {
                bool ok = outcome.Result is LocalContainerCouponStatus.Used or LocalContainerCouponStatus.Replay;
                await SendAckAsync(context, opcode, packet.Sequence, LocalContainerCouponPackets.CargoResult(ok), token);
            }

            if (outcome.Assets is { } assets)
            {
                await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
                if (cargo && assets.PersonalCargoCapacity > 0)
                {
                    await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence,
                        CargoPacket110(assets, 2), token);
                }
            }

            await context.RecordResultAsync("Client110ContainerCoupon" + outcome.Result, JsonSerializer.Serialize(new
            {
                slot,
                cargo,
                outcome.Reason
            }));
            return new("Client110ContainerCoupon" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class CrystalContractHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalCrystalContractSelectionDto dto;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.CrystalContractOpcode, packet.Body, 2);
                dto = LocalCrystalContractPackets.ReadSelection(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.CrystalContractOpcode, packet.Sequence,
                    LocalCrystalContractPackets.Rejected(0), token);
                return new("Client110CrystalSelectionRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalCrystalSelectionCommand(dto.Origin, dto.Selection), token);
            var outcome = effect.Outcome as LocalCrystalSelectionOutcome
                ?? throw new ProtocolException("Crystal selection owner omitted its outcome");
            if (outcome.Result == LocalCrystalSelectionStatus.LeaseLost)
                throw new ProtocolException("Crystal selection account owner is retired");

            bool accepted = outcome.Result is LocalCrystalSelectionStatus.Selected or LocalCrystalSelectionStatus.Replay;
            byte[] reply = accepted
                ? LocalCrystalContractPackets.Accepted(dto.Origin, outcome.Account.Selected!.Gameplay.CrystalContractSelection)
                : LocalCrystalContractPackets.Rejected(0);

            await SendAckAsync(context, Client110MallGiftPackets.CrystalContractOpcode, packet.Sequence, reply, token);
            if (!accepted)
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(CrystalSelectionFailureMessage(outcome)), token);
            }
            await context.RecordResultAsync("Client110CrystalSelection" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Origin,
                dto.Selection,
                Stored = outcome.Account.Selected?.Gameplay.CrystalContractSelection,
                outcome.Reason
            }));
            return new("Client110CrystalSelection" + outcome.Result, outcome.Reason);
        }

        private static string CrystalSelectionFailureMessage(LocalCrystalSelectionOutcome outcome)
            => outcome.Result == LocalCrystalSelectionStatus.PersistenceFailure
                ? "晶之契约选择保存失败，请稍后重试。"
                : outcome.Reason switch
                {
                    "Crystal contract is inactive" => "晶之契约未生效，无法更改晶块选择。",
                    "The selected crystal is unavailable" => "所选晶块数量不足，无法更改选择。",
                    "Crystal selection needs a selected character" or "Crystal selection needs the current initialized character"
                        => "角色尚未就绪，请稍后重试晶之契约选择。",
                    _ => "晶之契约选择失败，请确认角色状态后重试。"
                };
    }

    private sealed class GoldExpansionHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalGoldExpansionDto request;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.GoldExpansionOpcode, packet.Body, 14);
                request = LocalGoldExpansionPackets.Read(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.GoldExpansionOpcode, packet.Sequence,
                    LocalGoldExpansionPackets.Rejected(0), token);
                return new("Client110GoldExpansionRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalGoldExpansionCommand(packet.Sequence, request.Stage), token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Gold expansion owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Gold expansion owner lease lost");

            byte stage = outcome.Account.Selected?.Gameplay.GoldExpansion ?? 0;
            bool success = outcome.Result is LocalCommerceStatus.GoldExpanded or LocalCommerceStatus.Replayed;
            byte[] reply = success
                ? LocalGoldExpansionPackets.Accepted(stage)
                : LocalGoldExpansionPackets.Rejected(stage, outcome.Error);

            await SendAckAsync(context, Client110MallGiftPackets.GoldExpansionOpcode, packet.Sequence, reply, token);
            if (success && outcome.Assets is { } assets)
            {
                await SendNoticeAsync(context, Client110MallGiftPackets.GoldExpansionNoticeOpcode, packet.Sequence,
                    LocalGoldExpansionPackets.State(stage), token);
                await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            }

            await context.RecordResultAsync("Client110GoldExpansion" + outcome.Result, JsonSerializer.Serialize(new
            {
                RequestedStage = request.Stage,
                Stage = stage,
                outcome.Reason
            }));
            return new("Client110GoldExpansion" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class ItemAction110Handler(
        IFrameHandler? fallback,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.ItemActionOpcode, packet.Body, 19);
            var dto = LocalQuestTicketPackets.Read(trimmed);

            if (dto.Action == 72)
            {
                var effect = await context.Session.SubmitAsync(
                    new LocalMileageItemCommand(packet.Sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1), token);
                var outcome = effect.Outcome as LocalMileageItemOutcome
                    ?? throw new ProtocolException("Mileage item returned an unexpected owner result");
                if (outcome.Result == LocalMileageItemStatus.LeaseLost)
                    throw new ProtocolException("Mileage item account owner was retired");

                await SendAckAsync(context, Client110MallGiftPackets.ItemActionOpcode, packet.Sequence,
                    outcome.Result == LocalMileageItemStatus.Used ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto), token);
                if (outcome.Result is LocalMileageItemStatus.Used or LocalMileageItemStatus.Replay)
                {
                    var assets = outcome.Assets ?? throw new ProtocolException("Mileage item omitted its committed assets");
                    await SendNoticeAsync(context, Client110MallGiftPackets.MileageNoticeOpcode, packet.Sequence,
                        LocalMileagePackets.Snapshot(assets.Mileage.Balance, assets.Mileage.ByCashshop, assets.Mileage.Today), token);
                    await SendOrdinarySlotDelta188Async(context, packet.Sequence, assets, dto.Slot, token);
                }
                return new("Client110MileageItem" + outcome.Result, outcome.Reason);
            }

            if (dto.Action == 245)
            {
                var effect = await context.Session.SubmitAsync(
                    new LocalBattlePassExperienceItemCommand(packet.Sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1), token);
                var outcome = effect.Outcome as LocalBattlePassExperienceItemOutcome
                    ?? throw new ProtocolException("Battle Pass experience item owner omitted outcome");
                if (outcome.Result == LocalBattlePassExperienceItemStatus.LeaseLost)
                    throw new ProtocolException("Battle Pass account owner is retired");

                await SendAckAsync(context, Client110MallGiftPackets.ItemActionOpcode, packet.Sequence,
                    outcome.Result == LocalBattlePassExperienceItemStatus.Used ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto), token);
                if (outcome.Result is LocalBattlePassExperienceItemStatus.Used or LocalBattlePassExperienceItemStatus.Replay)
                {
                    var assets = outcome.Assets ?? throw new ProtocolException("Battle Pass experience item omitted committed assets");
                    await SendOrdinarySlotDelta188Async(context, packet.Sequence, assets, dto.Slot, token);
                    if (battlePass?.Invoke() is { } passDefinition)
                        await ProjectBattlePass110Async(context, packet.Sequence, outcome.Account, passDefinition, token);
                }
                return new("Client110BattlePassExpItem" + outcome.Result, outcome.Reason);
            }

            if (fallback is not null)
                return await fallback.HandleAsync(packet, context, token);

            _ = clock;
            await SendAckAsync(context, Client110MallGiftPackets.ItemActionOpcode, packet.Sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110ItemActionUnsupported", $"action={dto.Action}");
        }
    }

}
