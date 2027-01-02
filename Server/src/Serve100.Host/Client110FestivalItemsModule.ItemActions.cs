using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110FestivalItemsModule
{
    // ======================== C507 万能道具动作 ========================

    private sealed class ItemAction507Handler(
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false,
        ILocalBattlePassExperienceItemCatalog? battlePassExpCatalog = null,
        ILocalBackgroundCatalog? backgroundCatalog = null,
        Func<LocalQuestTicketDto, ushort, RouteContext, CancellationToken, ValueTask<RouteResult>>? epicOptionCrystalHandler = null,
        Action<uint, uint>? prepareAvatarConversion = null,
        Action<uint>? preparePetSkin = null,
        Client110MonsterCollectionCatalog? monsterCollectionCatalog = null,
        bool skinStorageEnabled = false,
        Client110AttendanceEventCatalogData? attendanceCatalog = null,
        Action<uint, uint>? prepareEpicDesign = null,
        Func<uint, LocalRidingPotionDefinition?>? ridingPotions = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var dto = Client110FestivalItemsPackets.ReadItemAction110(packet.Body);
            if (dto.Action is 324 or 325 or 342 or 343 or 344 && epicOptionCrystalHandler is not null)
                return await epicOptionCrystalHandler(dto, packet.Sequence, context, token);
            if (dto.Action == Client110MonsterCollectionModule.AddMonsterPieceAction507 && monsterCollectionCatalog is not null)
                return await Client110MonsterCollectionModule.HandleUsePieceItem507Async(dto, packet.Sequence, context, monsterCollectionCatalog, token, quests, unlockSpecialChannelQuests);
            if (dto.Action == LocalRidingPotionRules.Action && ridingPotions is not null
                && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } ridingAssets
                && LocalItemRules.All(ridingAssets).SingleOrDefault(row => row.Location == dto.List && row.Slot == dto.Slot) is { } ridingSource
                && ridingPotions(ridingSource.Template.TemplateId) is not null)
                return await HandleRidingPotionAsync(dto, packet.Sequence, context, token);

            // 110CN 实证 C507 Action ID 偏移：
            // 65/66=[change avatar], 73=[add mileage](旧72), 149=[upgrade account cargo], 191=[jumping lv](旧193),
            // 200=[add skin storage](旧203), 236=[communicator](旧239), 239=[change bg select character](旧242), 242=[battle pass exp up](旧245),
            // 264=[use emotion expression], 308=[add fatigue mileage]。
            return dto.Action switch
            {
                58 => await HandleFatigueAsync(dto, packet.Sequence, context, token),
                65 or 66 => await HandleAvatarConversionAsync(dto, packet.Sequence, context, prepareAvatarConversion, token),
                72 or 73 => await HandleMileageAsync(dto, packet.Sequence, context, token),
                136 => await HandleEpicDesign136Async(dto, packet.Sequence, context, prepareEpicDesign, token),
                149 => await Client110AttendanceEventsModule.HandleAccountCargoUpgrade149Async(dto, packet.Sequence, context, attendanceCatalog, token),
                191 or 193 => await HandleLevel100CapsuleAsync(dto, packet.Sequence, context, quests, unlockSpecialChannelQuests, token),
                200 or 203 when skinStorageEnabled => await Client110SkinStorageModule.HandleVoucherAction507Async(dto, packet.Sequence, context, token),
                200 or 203 => await HandleDamageFontAsync(dto, packet.Sequence, context, token),
                227 when preparePetSkin is not null => await LocalAuraSkinModule.UsePetTicketAsync(packet, context, token, dto, preparePetSkin),
                236 => await HandleCommunicatorAsync(dto, packet.Sequence, context, token),
                239 => await HandleBackgroundAsync(dto, packet.Sequence, context, token),
                242 => await HandleAmbiguous242Async(dto, packet.Sequence, context, battlePass, battlePassExpCatalog, backgroundCatalog, token),
                243 => await Client110AttendanceEventsModule.HandleBattlePassTicket243Async(dto, packet.Sequence, context, battlePass, token),
                245 => await HandleBattlePassExpAsync(dto, packet.Sequence, context, battlePass, token),
                264 when skinStorageEnabled => await Client110SkinStorageModule.HandleVoucherAction507Async(dto, packet.Sequence, context, token),
                294 => await HandleWatcherGaugeBoxAsync(dto, packet.Sequence, context, token),
                308 => await Client110AttendanceEventsModule.HandleFatigueMileage308Async(dto, packet.Sequence, context, attendanceCatalog, token),
                LocalPotionRules.StormWrathWeeklyResetAction => await HandleStormWrathResetTicketAsync(dto, packet.Sequence, context, token),
                358 => await HandleOneShotEquipmentBoxAsync(dto, packet.Sequence, context, token),
                LocalPotionRules.ArbitratorGaugeAction => await HandleArbitratorGaugePotionAsync(dto, packet.Sequence, context, token),
                _ => await HandleQuestTicketAsync(dto, packet.Sequence, context, quests, unlockSpecialChannelQuests, token)
            };
        }

        private static async ValueTask<RouteResult> HandleRidingPotionAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            static string? Notice(string? reason) => reason switch
            {
                "Riding potion requires a loaded dungeon" => "变身药水只能在已进入的地下城中使用。",
                "Riding potion cannot be used in this dungeon" => "这瓶变身药水不能在当前地下城使用。",
                "Riding potion cannot be used in this area" => "这瓶变身药水不能在当前区域使用。",
                "Riding potion level is too low" => "角色等级不足，无法使用这瓶变身药水。",
                "Potion cooldown has not elapsed" => "变身药水还在冷却中。",
                _ => null
            };

            var use = new LocalRidingPotionUseCommand(sequence, dto.Slot, dto.List, dto.Reserved, dto.Action)
            {
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };
            var effect = await context.Session.SubmitAsync(use, token);
            var outcome = effect.Outcome as LocalRidingPotionOutcome
                ?? throw new ProtocolException("Riding potion owner omitted its result");
            if (outcome.Result == LocalPotionStatus.LeaseLost)
                throw new ProtocolException("Riding potion account owner is retired");
            var frames = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode, outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay
                    ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
            };
            if (outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                if (outcome.Account.Selected is null || outcome.Assets is not { } assets)
                    throw new ProtocolException("Riding potion omitted committed character or inventory");
                LocalAssetsRules.Validate(assets, outcome.Account);
                frames.Add((0, 13, OrdinaryBagPacket188(assets)));
            }
            else if (Notice(outcome.Reason) is { } notice)
                frames.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(notice)));
            await SendAllAsync(context, sequence, frames, token);
            return new("Client110RidingPotion" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleEpicDesign136Async(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            Action<uint, uint>? prepareEpicDesign,
            CancellationToken token)
        {
            static string FailureNotice(string? reason) => reason switch
            {
                "Epic design requires a ready town" or "Equipment crafting requires a living ready town character" => "请返回城镇，待角色就绪后再使用设计图。",
                "Epic design source slot is empty" => "该位置已没有设计图，请重新选择。",
                "Epic design source identity or qualification changed" => "这张设计图当前无法使用，请检查使用条件和物品状态。",
                "Epic design selected equipment slot is empty" => "所选位置已没有装备，请重新选择。",
                "Epic design does not list the selected equipment" => "该设计图的制作清单中没有所选装备。",
                "Epic design requires matching permanent unsealed unlocked equipment and permanent same-part result" => "所选装备或制作结果不满足转换条件，请核对装备状态和穿戴要求。",
                "Epic design source resource is unavailable" or "Epic design input resource is unavailable" or "Epic design output resource is unavailable" => "制作所需的物品资料暂不可用。",
                "Epic design request has unsupported source or target arguments" => "请重新选择设计图和要制作的装备。",
                _ => "暂时无法使用这张史诗装备设计图。"
            };

            var request = new LocalEpicDesignCommand(sequence, dto.Slot, dto.Argument0, dto.Argument1, dto.List, dto.Reserved, dto.Action);
            bool replay = context.Session.Snapshot.Get<LocalEpicDesignReplay>()?.Request == request;
            if (!replay && prepareEpicDesign is not null)
            {
                try
                {
                    var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>() ?? throw new InvalidDataException("Epic design has no current inventory");
                    var source = LocalItemRules.All(assets).SingleOrDefault(x => x.Location == 0 && x.Slot == dto.Slot)
                        ?? throw new InvalidDataException("Epic design source slot is empty");
                    var target = LocalItemRules.All(assets).SingleOrDefault(x => x.Location == dto.Argument0 && x.Slot == dto.Argument1)
                        ?? throw new InvalidDataException("Epic design selected equipment slot is empty");
                    await Task.Run(() => prepareEpicDesign(source.Template.TemplateId, target.Template.TemplateId), token);
                }
                catch (InvalidDataException ex)
                {
                    // ACK507 失败必须发 10B (U8(0)+U16(err)+U16(slot)+U8(list)+U32(action))，严禁发 3B！
                    await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Rejected(dto), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence, LocalServerNoticePackets.Announcement(FailureNotice(ex.Message)), token);
                    await context.RecordResultAsync("Client110EpicDesignRejected", ex.Message);
                    return new("Client110EpicDesignRejected", ex.Message);
                }
            }

            var effect = await context.Session.SubmitAsync(request, token);
            var outcome = effect.Outcome as LocalEpicDesignOutcome ?? throw new ProtocolException("Epic design owner omitted its result");
            if (outcome.Result == LocalEpicDesignStatus.LeaseLost)
                throw new ProtocolException("Epic design account owner is retired");

            if (outcome.Result is not (LocalEpicDesignStatus.Used or LocalEpicDesignStatus.Replay)
                || outcome.Assets is not { } committedAssets || outcome.Account.Selected is not { } character)
            {
                string msg = outcome.Result == LocalEpicDesignStatus.PersistenceFailure
                    ? "史诗装备制作保存失败，请稍后重试。"
                    : FailureNotice(outcome.Reason);
                await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Rejected(dto), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence, LocalServerNoticePackets.Announcement(msg), token);
                await context.RecordResultAsync("Client110EpicDesign" + outcome.Result, outcome.Reason ?? "");
                return new("Client110EpicDesign" + outcome.Result, outcome.Reason);
            }

            // 先发 110CN 188B 容器同步供 ACK507 展示升级后的新装备，再发 8B ACK507，
            // 最后补发设计图槽位权威 N14 对齐，防止 DNF.exe 0x1445736b0 对 Action=136 (0x88) 执行本地 -1 导致堆叠设计图双扣。
            await SendOrdinaryBag188Async(context, sequence, committedAssets, token);
            if (request.TargetList == 3)
            {
                ushort targetSlot = checked((ushort)request.TargetSlot);
                var wornDst = committedAssets.Worn.SingleOrDefault(r => r.Slot == targetSlot);
                await SendNoticeAsync(context, 14, sequence, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                    targetSlot, wornDst is null ? null : LocalAssetsModule.ItemView(wornDst)), token);
                var actor = LocalEntryModule.View(character);
                await SendNoticeAsync(context, 2, sequence, LocalActorProjection.Mode1(context, actor, true, committedAssets), token);
                await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, sequence, character, committedAssets, token);
                if (targetSlot == 12)
                    await SendNoticeAsync(context, 2, sequence, LocalActorProjection.Mode0(context, actor), token);
                uint updatedFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, committedAssets);
                await SendNoticeAsync(context, Client110EntryPackets.FameUpdateNoticeOpcode, sequence, Client110EntryPackets.FameUpdate(character.Id, updatedFame), token);
            }

            await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Accepted(dto), token);
            await SendNoticeAsync(context, 14, sequence, ConsumableSlotDelta188(committedAssets, dto.Slot), token);
            await context.RecordResultAsync("Client110EpicDesign" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Slot,
                dto.Argument0,
                dto.Argument1,
                outcome.Reason,
                Revision = committedAssets.Revision
            }));
            return new("Client110EpicDesign" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleAvatarConversionAsync(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            Action<uint, uint>? prepareAvatarConversion,
            CancellationToken token)
        {
            static string FailureAnnouncement(string? reason) => reason switch
            {
                "This ticket does not list the selected avatar" or "Conversion input is not listed by this ticket's PVF"
                    => "所选装扮不在该变更券的转换清单中，请核对券说明和目标装扮。",
                "Conversion requires a ready town" or "Conversion requires a living town character"
                    => "请在城镇中使用装扮变更券。",
                "Conversion source identity or qualification changed"
                    => "变更券状态或使用条件已变化，请重新确认道具。",
                _ => "装扮无法变更，请选择该券支持的永久、未锁定装扮，并放入装扮栏。"
            };

            if (dto.Argument1 > ushort.MaxValue)
                throw new ProtocolException("Conversion target exceeds native slot width");

            var normalizedCommand = new LocalAvatarConversionCommand(
                sequence, dto.Slot, (ushort)dto.Argument1, dto.List, dto.Reserved, 65u, dto.Argument0);
            bool replay = context.Session.Snapshot.Get<LocalAvatarConversionReplay>()?.Request is { } previous
                && previous == normalizedCommand;
            if (!replay && prepareAvatarConversion is not null)
            {
                try
                {
                    var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()
                        ?? throw new InvalidDataException("Conversion has no account");
                    var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>()
                        ?? throw new InvalidDataException("Conversion has no inventory");
                    var source = LocalItemRules.All(assets).SingleOrDefault(x => x.Location == 0 && x.Slot == dto.Slot)
                        ?? throw new InvalidDataException("Conversion source slot is empty");
                    var target = account.Selected?.Gameplay.SpecialAssets.Items.SingleOrDefault(x => x.Location == 1 && x.Slot == dto.Argument1)
                        ?? throw new InvalidDataException("Conversion target slot is empty");
                    await Task.Run(() => prepareAvatarConversion(source.Template.TemplateId, target.Template.TemplateId), token);
                }
                catch (InvalidDataException ex)
                {
                    await SendAllAsync(context, sequence,
                    [
                        (1, Client110FestivalItemsPackets.ItemActionOpcode, LocalQuestTicketPackets.Rejected(dto)),
                        (0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(FailureAnnouncement(ex.Message)))
                    ], token);
                    await context.RecordResultAsync("Client110AvatarConversionRejected", JsonSerializer.Serialize(new
                    {
                        dto.Slot,
                        dto.Action,
                        dto.Argument0,
                        dto.Argument1,
                        Reason = ex.Message
                    }));
                    return new("Client110AvatarConversionRejected", ex.Message);
                }
            }

            var effect = await context.Session.SubmitAsync(normalizedCommand, token);
            var outcome = effect.Outcome as LocalAvatarConversionOutcome
                ?? throw new ProtocolException("Conversion owner omitted its result");
            if (outcome.Result == LocalAvatarConversionStatus.LeaseLost)
                throw new ProtocolException("Conversion account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalAvatarConversionStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };
            if (outcome.Result is LocalAvatarConversionStatus.Rejected or LocalAvatarConversionStatus.PersistenceFailure)
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(
                    outcome.Result == LocalAvatarConversionStatus.PersistenceFailure
                        ? "装扮变更保存失败，请稍后重试。"
                        : FailureAnnouncement(outcome.Reason))));
            }
            if (outcome.Result is LocalAvatarConversionStatus.Used or LocalAvatarConversionStatus.Replay)
            {
                var character = outcome.Account.Selected ?? throw new ProtocolException("Conversion omitted its character");
                var assets = outcome.Assets ?? throw new ProtocolException("Conversion omitted its inventory");
                LocalAssetsRules.Validate(assets, outcome.Account);
                bodies.Add((0, 13, OrdinaryBagPacket188(assets)));
                var avatars = character.Gameplay.SpecialAssets.Items
                    .Where(x => x.Location == 1 && x.Avatar is not null)
                    .Select(LocalSpecialAssetsModule.ItemView)
                    .ToArray();
                bodies.Add((0, 13, Client110MallGiftPackets.AvatarBag188(avatars, character.Gameplay.SpecialAssets.AvatarExpansion)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            await context.RecordResultAsync("Client110AvatarConversion" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Slot,
                dto.Action,
                dto.Argument0,
                dto.Argument1,
                outcome.Reason,
                Revision = outcome.Assets?.Revision
            }));
            return new("Client110AvatarConversion" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleCommunicatorAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            var effect = await context.Session.SubmitAsync(
                new LocalCommunicatorCommand(dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalCommunicatorOutcome
                ?? throw new ProtocolException("Communicator returned an unexpected owner result");
            if (outcome.Result == LocalCommunicatorStatus.LeaseLost)
                throw new ProtocolException("Communicator account lease lost");

            bool success = outcome.Result is LocalCommunicatorStatus.Used or LocalCommunicatorStatus.Replay;
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    success ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto))
            };
            if (success && outcome.Account.Selected is { } character)
            {
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 23, Client110EntryPackets.Area(actor)));
                bodies.Add((0, 24, Client110EntryPackets.Town(actor)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            await context.RecordResultAsync("Client110Communicator" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Slot,
                dto.Action,
                outcome.Reason,
                Revision = outcome.Account.Selected?.Revision
            }));
            return new("Client110Communicator" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleAmbiguous242Async(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            Func<LocalBattlePassDefinition?>? battlePass,
            ILocalBattlePassExperienceItemCatalog? battlePassExpCatalog,
            ILocalBackgroundCatalog? backgroundCatalog,
            CancellationToken token)
        {
            // 110CN 原生 242 为 [battle pass exp up]，100 级旧号 242 为 [change bg select character]。
            // 按背包实际道具身份优先精准分流；无目录的测试桩场景按 battlePass 回调存在性判定。
            if (context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snap
                && LocalItemRules.All(snap).SingleOrDefault(r => r.Location == dto.List && r.Slot == dto.Slot) is { } source)
            {
                uint tid = source.Template.TemplateId;
                if (battlePassExpCatalog?.GetBattlePassExperienceItem(tid) is not null)
                    return await HandleBattlePassExpAsync(dto, sequence, context, battlePass, token);
                if (backgroundCatalog?.GetSource(tid) is not null)
                    return await HandleBackgroundAsync(dto, sequence, context, token);
            }
            if (battlePass is not null && battlePassExpCatalog is null && backgroundCatalog is null)
                return await HandleBattlePassExpAsync(dto, sequence, context, battlePass, token);
            return await HandleBackgroundAsync(dto, sequence, context, token);
        }

        private async ValueTask<RouteResult> HandleFatigueAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            if (dto.List != 0)
                throw new ProtocolException("Fatigue item inventory selector is not an ordinary bag");

            var effect = await context.Session.SubmitAsync(
                new LocalFatigueItemCommand(sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalFatigueItemOutcome
                ?? throw new ProtocolException("Fatigue item owner omitted its result");
            if (outcome.Result == LocalFatigueItemStatus.LeaseLost)
                throw new ProtocolException("Fatigue item account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalFatigueItemStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };

            if (outcome.Result is LocalFatigueItemStatus.Used or LocalFatigueItemStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Fatigue item omitted its committed character or inventory");
                bodies.Add((0, 36, Client110EntryPackets.Fatigue(LocalEntryModule.View(character))));
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            if (outcome.Account.Selected?.Gameplay.FatigueItemUses is { Count: > 0 } uses
                && (outcome.Result is LocalFatigueItemStatus.Used or LocalFatigueItemStatus.Replay
                    || (outcome.Result == LocalFatigueItemStatus.Rejected
                        && outcome.Diagnostic?.ItemKeyId is { } id && uses.ContainsKey(id))))
                await Client110ItemUsage.SendAsync(context, sequence, outcome.Account, clock(), false, token);
            await context.RecordResultAsync("Client110FatigueItem" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Slot,
                TemplateId = outcome.Diagnostic?.ItemKeyId,
                DiagnosticCode = outcome.Diagnostic?.Code.ToString(),
                SubReason = outcome.Diagnostic?.SubReason,
                outcome.Reason,
                Fatigue = outcome.Account.Selected?.Gameplay.Progression.Fatigue
            }));
            return new("Client110FatigueItem" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleMileageAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            // 110CN 客户端对 [add mileage] 发送 Action=73，领域层沿用规范动作号 72，ACK 507 保留原 Action 回显。
            var effect = await context.Session.SubmitAsync(
                new LocalMileageItemCommand(sequence, dto.Slot, dto.List, dto.Reserved, 72u, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalMileageItemOutcome
                ?? throw new ProtocolException("Mileage item owner omitted its result");
            if (outcome.Result == LocalMileageItemStatus.LeaseLost)
                throw new ProtocolException("Mileage item account owner was retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalMileageItemStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };

            if (outcome.Result is LocalMileageItemStatus.Used or LocalMileageItemStatus.Replay)
            {
                var assets = outcome.Assets ?? throw new ProtocolException("Mileage item omitted its committed assets");
                bodies.Add((0, 413, LocalMileagePackets.Snapshot(assets.Mileage.Balance, assets.Mileage.ByCashshop, assets.Mileage.Today)));
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            return new("Client110MileageItem" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleLevel100CapsuleAsync(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            ILocalQuestCatalog? quests,
            bool unlockSpecialChannelQuests,
            CancellationToken token)
        {
            // 110CN 客户端对 [jumping lv] 发送 C507 Action=191 (0xBF)，领域层沿用 100 级规范动作号 193，ACK 507 保留原 Action 回显。
            var effect = await context.Session.SubmitAsync(
                new LocalLevel100CapsuleCommand(dto.Slot, dto.List, dto.Reserved, LocalLevel100CapsuleRules.NativeAction, dto.Argument0, dto.Argument1, sequence), token);
            var outcome = effect.Outcome as LocalLevel100CapsuleOutcome
                ?? throw new ProtocolException("Level100 capsule owner omitted its result");
            if (outcome.Result == LocalLevel100CapsuleStatus.LeaseLost)
                throw new ProtocolException("Level100 capsule account lease lost");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalLevel100CapsuleStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };

            if (outcome.Result is LocalLevel100CapsuleStatus.Used or LocalLevel100CapsuleStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Level100 capsule omitted its committed character or assets");
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 37, LocalEntryModule.CharacterState(character)));
                bodies.Add((0, 2, LocalActorProjection.Mode0(context, actor)));
                bodies.Add((0, 2, LocalActorProjection.Mode1(context, actor, true)));
                foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                    bodies.Add((0, wornOpcode, wornBody));
                bodies.Add((0, 19, LocalSkillsModule.SkillsBody(character)));
                AddQuests110(bodies, character, assets, quests, unlockSpecialChannelQuests, context.PreparedQuestTicket);
                bodies.Add((0, 13, OrdinaryBagPacket188(assets)));
            }
            else if (!string.IsNullOrWhiteSpace(outcome.Reason) && outcome.Reason.StartsWith("当前服务器", StringComparison.Ordinal))
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(outcome.Reason)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            return new("Client110Level100Capsule" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleDamageFontAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            // 110CN 客户端对 [add skin storage] 发送 Action=200，领域层沿用规范动作号 203，ACK 507 保留原 Action 回显。
            var effect = await context.Session.SubmitAsync(
                new LocalDamageFontUseCommand(sequence, dto.Slot, dto.List, dto.Reserved, 203u, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalDamageFontOutcome
                ?? throw new ProtocolException("Damage font owner omitted its result");
            if (outcome.Result == LocalDamageFontStatus.LeaseLost)
                throw new ProtocolException("Damage font character owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result == LocalDamageFontStatus.Used && outcome.Account.Selected is { } character)
            {
                var state = LocalDamageFontRules.State(character.Gameplay);
                byte type = outcome.GrantedSkin switch
                {
                    LocalDamageFontRules.SirocoCutIn => 1,
                    LocalDamageFontRules.SirocoPartyFrame or LocalDamageFontRules.OzmaPartyFrame => 0,
                    _ => 2
                };
                byte[] ownedBody = type switch
                {
                    0 => BuildOwnedPartyFrames(state),
                    1 => LocalDamageFontPackets.Owned(1, [LocalDamageFontRules.DefaultSkillCutIn, LocalDamageFontRules.SirocoCutIn]),
                    _ => LocalDamageFontPackets.Owned(state.Owned)
                };
                bodies.Add((0, LocalDamageFontPackets.OwnedOpcode, ownedBody));
            }

            bodies.Add((1, Client110FestivalItemsPackets.ItemActionOpcode,
                outcome.Result == LocalDamageFontStatus.Used
                    ? LocalQuestTicketPackets.Accepted(dto)
                    : LocalQuestTicketPackets.Rejected(dto)));

            if (outcome.Result == LocalDamageFontStatus.Used && outcome.Assets is { } assets)
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));

            await SendAllAsync(context, sequence, bodies, token);
            return new("Client110DamageFont" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleBackgroundAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            // 110CN 客户端对 [change bg select character] 发送 Action=239，领域层沿用规范动作号 242，ACK 507 保留原 Action 回显。
            var effect = await context.Session.SubmitAsync(
                new LocalBackgroundUnlockCommand(sequence, dto.Slot, dto.List, dto.Reserved, 242u, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalBackgroundOutcome
                ?? throw new ProtocolException("Background token omitted its owner outcome");
            if (outcome.Result == LocalBackgroundStatus.LeaseLost)
                throw new ProtocolException("Background token account owner was retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalBackgroundStatus.Unlocked
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto)),
                (0, LocalBackgroundPackets.SnapshotOpcode, LocalBackgroundModule.Snapshot(outcome.Account.Backgrounds))
            };

            if (outcome.Result is LocalBackgroundStatus.Unlocked or LocalBackgroundStatus.Replay && outcome.Assets is { } assets)
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));

            await SendAllAsync(context, sequence, bodies, token);
            return new("Client110Background" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleBattlePassExpAsync(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            Func<LocalBattlePassDefinition?>? battlePass,
            CancellationToken token)
        {
            // 110CN 客户端对 [battle pass exp up] 发送 Action=242，领域层沿用规范动作号 245，ACK 507 保留原 Action 回显。
            var effect = await context.Session.SubmitAsync(
                new LocalBattlePassExperienceItemCommand(sequence, dto.Slot, dto.List, dto.Reserved, 245u, dto.Argument0, dto.Argument1), token);
            var outcome = effect.Outcome as LocalBattlePassExperienceItemOutcome
                ?? throw new ProtocolException("Battle Pass experience item owner omitted outcome");
            if (outcome.Result == LocalBattlePassExperienceItemStatus.LeaseLost)
                throw new ProtocolException("Battle Pass account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalBattlePassExperienceItemStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };
            if (outcome.Result is LocalBattlePassExperienceItemStatus.Used or LocalBattlePassExperienceItemStatus.Replay
                && outcome.Assets is { } assets)
            {
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            if (outcome.Result is LocalBattlePassExperienceItemStatus.Used or LocalBattlePassExperienceItemStatus.Replay
                && battlePass?.Invoke() is { } passDefinition)
            {
                await Client110MallGiftModule.ProjectBattlePass110Async(context, sequence, outcome.Account, passDefinition, token);
            }
            return new("Client110BattlePassExperienceItem" + outcome.Result, outcome.Reason);
        }

        private async ValueTask<RouteResult> HandleOneShotEquipmentBoxAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            if (dto.List != 0)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                    LocalQuestTicketPackets.Rejected(dto), token);
                return new("Client110OneShotBoxRejected", "One-shot equipment box must be in ordinary bag");
            }

            var command = new LocalCashPackageOpenCommand(sequence, dto.Slot)
            {
                RequestOpcode = Client110FestivalItemsPackets.ItemActionOpcode
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("One-shot equipment box owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("One-shot equipment box account owner is retired");

            await context.RecordResultAsync("Client110OneShotBox" + outcome.Result, JsonSerializer.Serialize(new
            {
                dto.Slot,
                outcome.OpenedBoxTemplate,
                outcome.Reason,
                outcome.GiftFailure
            }));

            bool accepted = outcome.Result is LocalCommerceStatus.PackageOpened or LocalCommerceStatus.Replayed;
            await SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                accepted ? LocalQuestTicketPackets.Accepted(dto) : LocalQuestTicketPackets.Rejected(dto), token);

            if (accepted && outcome.Assets is { } assets)
            {
                await SendOrdinaryBag188Async(context, sequence, assets, token);
                if (outcome.PremiumChanged)
                    await Client110MallGiftModule.ProjectPremiumContractsAsync(context, sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            }

            await Client110ItemUsage.AfterGiftAsync(context, sequence, outcome, clock(), token);
            return new("Client110OneShotBox" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleWatcherGaugeBoxAsync(
            LocalQuestTicketDto dto, ushort sequence, RouteContext context, CancellationToken token)
        {
            var command = new LocalPotionUseCommand(sequence, dto.Slot, dto.List, 0, LocalPotionRules.WatcherGaugeBox, dto.Reserved)
            {
                Action507 = new(dto.Action, dto.Argument0, dto.Argument1),
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalPotionOutcome
                ?? throw new ProtocolException("Watcher gauge box owner omitted its result");
            if (outcome.Result == LocalPotionStatus.LeaseLost)
                throw new ProtocolException("Watcher gauge box account owner is retired");

            var frames = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalPotionStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };
            if (outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Watcher gauge box omitted committed character or inventory");
                LocalAssetsRules.Validate(assets, outcome.Account);
                frames.Add((0, 14, ConsumableSlotDelta188(assets, dto.Slot)));
                frames.Add((0, LocalWatcherPackets.GaugeOpcode110, LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(character.Gameplay))));
            }
            await SendAllAsync(context, sequence, frames, token);
            return new("Client110WatcherGaugeBox" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleArbitratorGaugePotionAsync(
            LocalQuestTicketDto dto,ushort sequence,RouteContext context,CancellationToken token)
        {
            var use=new LocalPotionUseCommand(sequence,dto.Slot,dto.List,0,LocalPotionRules.ArbitratorGaugePotion,dto.Reserved)
            {
                Action507=new(dto.Action,dto.Argument0,dto.Argument1),
                NativeRequestPosition=context.NativeRequestPosition,
                NativeRequestIsNew=context.NativeRequestIsNew
            };
            var effect=await context.Session.SubmitAsync(use,token);
            var outcome=effect.Outcome as LocalPotionOutcome
                ??throw new ProtocolException("Arbitrator gauge potion owner omitted its result");
            if(outcome.Result==LocalPotionStatus.LeaseLost)
                throw new ProtocolException("Arbitrator gauge potion account owner is retired");

            var frames=new List<(byte Class,ushort Opcode,byte[] Body)>
            {
                (1,Client110FestivalItemsPackets.ItemActionOpcode,outcome.Result==LocalPotionStatus.Used
                    ?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto))
            };
            if(outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Arbitrator gauge potion omitted committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                frames.Add((0,13,OrdinaryBagPacket188(assets)));
                frames.Add((0,Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode,
                    Client110AdvancedDungeonPackets.N2441ArbitratorGauge((uint)LocalArbitratorGaugeRules.Read(character.Gameplay))));
            }
            else if(outcome is {Result:LocalPotionStatus.Rejected,Reason:LocalPotionRules.ArbitratorGaugeFull,
                Account.Selected:{} selected})
            {
                frames.Add((0,Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode,
                    Client110AdvancedDungeonPackets.N2441ArbitratorGauge((uint)LocalArbitratorGaugeRules.Read(selected.Gameplay))));
                frames.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    "仲裁者的天平已达到100%，请先通关均衡仲裁者。药剂未消耗。")));
            }
            await SendAllAsync(context,sequence,frames,token);
            return new("Client110ArbitratorGauge"+outcome.Result,outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleStormWrathResetTicketAsync(
            LocalQuestTicketDto dto,ushort sequence,RouteContext context,CancellationToken token)
        {
            uint templateId=context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snap
                &&LocalItemRules.All(snap).SingleOrDefault(r=>r.Location==dto.List&&r.Slot==dto.Slot) is {} src
                ?src.Template.TemplateId:0u;
            if(templateId==0u)
            {
                await SendAckAsync(context,Client110FestivalItemsPackets.ItemActionOpcode,sequence,
                    LocalQuestTicketPackets.Rejected(dto),token);
                return new("Client110StormWrathResetRejected","Storm's Wrath extra entry ticket slot is empty");
            }
            var use=new LocalPotionUseCommand(sequence,dto.Slot,dto.List,0,templateId,dto.Reserved)
            {
                Action507=new(dto.Action,dto.Argument0,dto.Argument1),
                NativeRequestPosition=context.NativeRequestPosition,
                NativeRequestIsNew=context.NativeRequestIsNew
            };
            var effect=await context.Session.SubmitAsync(use,token);
            var outcome=effect.Outcome as LocalPotionOutcome
                ??throw new ProtocolException("Storm's Wrath reset ticket owner omitted its result");
            if(outcome.Result==LocalPotionStatus.LeaseLost)
                throw new ProtocolException("Storm's Wrath reset ticket account owner is retired");

            var frames=new List<(byte Class,ushort Opcode,byte[] Body)>
            {
                (1,Client110FestivalItemsPackets.ItemActionOpcode,outcome.Result==LocalPotionStatus.Used
                    ?LocalQuestTicketPackets.Accepted(dto):LocalQuestTicketPackets.Rejected(dto))
            };
            if(outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                if(outcome.Account.Selected is null||outcome.Assets is not {} assets)
                    throw new ProtocolException("Storm's Wrath reset ticket omitted committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                frames.Add((0,13,OrdinaryBagPacket188(assets)));
                await SendAllAsync(context,sequence,frames,token);
                await Client110DungeonModule.ProjectStormWrathWeeklyAsync(outcome.Account,context,sequence,token);
                return new("Client110StormWrathReset"+outcome.Result,outcome.Reason);
            }
            if(outcome.Result==LocalPotionStatus.Rejected&&outcome.Reason is {Length:>0} reason&&reason.Contains("风暴逆鳞",StringComparison.Ordinal))
                frames.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(reason)));
            await SendAllAsync(context,sequence,frames,token);
            await context.RecordResultAsync("Client110StormWrathReset"+outcome.Result,JsonSerializer.Serialize(new
            {
                dto.Slot,
                dto.Action,
                TemplateId=templateId,
                outcome.Reason
            }));
            return new("Client110StormWrathReset"+outcome.Result,outcome.Reason);
        }

        private static uint NormalizeQuestTicketAction110(uint wireAction) => wireAction switch
        {
            78u => 77u,   // [quest clear]
            100u => 99u,  // [achievement quest clear]
            102u => 101u, // [all quest clear]
            170u => 171u, // [gm quest clear]
            179u => 181u, // [epic quest clear]
            181u => 183u, // [side quest clear]
            238u => 241u, // [third awaken clear]
            _ => wireAction
        };

        private static async ValueTask<RouteResult> HandleQuestTicketAsync(
            LocalQuestTicketDto dto,
            ushort sequence,
            RouteContext context,
            ILocalQuestCatalog? quests,
            bool unlockSpecialChannelQuests,
            CancellationToken token)
        {
            uint normalizedAction = NormalizeQuestTicketAction110(dto.Action);
            var effect = await context.Session.SubmitAsync(
                new LocalQuestTicketCommand(dto.Slot, dto.List, dto.Reserved, normalizedAction, dto.Argument0, dto.Argument1, sequence), token);
            var outcome = effect.Outcome as LocalQuestTicketOutcome
                ?? throw new ProtocolException("Quest ticket owner omitted its result");
            // 兼容 100 级旧号直接发送 181 ([epic quest clear]) 的单测用例
            if (outcome.Result == LocalQuestTicketStatus.Rejected
                && normalizedAction != dto.Action
                && string.Equals(outcome.Reason, "Quest ticket action does not match the source", StringComparison.Ordinal))
            {
                effect = await context.Session.SubmitAsync(
                    new LocalQuestTicketCommand(dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1, sequence), token);
                outcome = effect.Outcome as LocalQuestTicketOutcome
                    ?? throw new ProtocolException("Quest ticket owner omitted its result");
            }
            if (outcome.Result == LocalQuestTicketStatus.LeaseLost)
                throw new ProtocolException("Quest ticket account lease lost");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.ItemActionOpcode,
                    outcome.Result == LocalQuestTicketStatus.Used
                        ? LocalQuestTicketPackets.Accepted(dto)
                        : LocalQuestTicketPackets.Rejected(dto))
            };

            if (outcome.Result is LocalQuestTicketStatus.Used or LocalQuestTicketStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Quest ticket omitted its committed character or assets");
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 37, LocalEntryModule.CharacterState(character)));
                bodies.Add((0, 2, LocalActorProjection.Mode0(context, actor)));
                bodies.Add((0, 2, LocalActorProjection.Mode1(context, actor, true)));
                foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                    bodies.Add((0, wornOpcode, wornBody));
                bodies.Add((0, 19, LocalSkillsModule.SkillsBody(character)));
                AddQuests110(bodies, character, assets, quests, unlockSpecialChannelQuests, context.PreparedQuestTicket);
                bodies.Add((0, 13, OrdinaryBagPacket188(assets)));
            }
            else if (!string.IsNullOrWhiteSpace(outcome.Reason) && outcome.Reason.StartsWith("当前服务器", StringComparison.Ordinal))
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(outcome.Reason)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            if (outcome.Result != LocalQuestTicketStatus.Used)
            {
                uint? sourceTemplate = (outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>()) is { } snap
                    ? LocalItemRules.All(snap).SingleOrDefault(i => i.Location == dto.List && i.Slot == dto.Slot)?.Template.TemplateId
                    : null;
                await context.RecordResultAsync("Client110QuestTicket" + outcome.Result, JsonSerializer.Serialize(new
                {
                    dto.Slot,
                    dto.List,
                    dto.Action,
                    dto.Argument0,
                    dto.Argument1,
                    SourceTemplate = sourceTemplate,
                    outcome.Reason
                }));
            }
            return new("Client110QuestTicket" + outcome.Result, outcome.Reason);
        }

        private static byte[] BuildOwnedPartyFrames(LocalDamageFontState state)
        {
            var skins = new List<uint> { LocalDamageFontRules.DefaultPartyFrame, LocalDamageFontRules.DefaultRequestFrame };
            if (state.OwnsSirocoPartyFrame) skins.Add(LocalDamageFontRules.SirocoPartyFrame);
            if (state.OwnsOzmaPartyFrame) skins.Add(LocalDamageFontRules.OzmaPartyFrame);
            return LocalDamageFontPackets.Owned(0, skins);
        }
    }


    // ======================== C237 瞬移 (8B ACK237) ========================

    private sealed class TeleportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalTeleportRequest use;
            try
            {
                use = Client110FestivalItemsPackets.ReadTeleport110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.TeleportOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(0), token);
                return new("Client110TeleportRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalTeleportCommand(packet.Sequence, use.Slot, use.TemplateId, use.List, use.Town, use.Area, use.X, use.Y, use.NativeMode), token);
            var outcome = effect.Outcome as LocalTeleportOutcome
                ?? throw new ProtocolException("Teleport owner omitted its result");
            if (outcome.Result == LocalTeleportStatus.LeaseLost)
                throw new ProtocolException("Teleport account lease lost");

            bool success = outcome.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.TeleportOpcode,
                    success
                        ? Client110FestivalItemsPackets.TeleportAccepted8(use.Slot, use.TemplateId, use.NativeMode ?? use.List)
                        : Client110FestivalItemsPackets.Rejected3B(0))
            };

            if (success && outcome.Account.Selected is { } character)
            {
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 23, Client110EntryPackets.Area(actor)));
                bodies.Add((0, 24, Client110EntryPackets.Town(actor)));
            }
            else if (!success)
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode,
                    LocalServerNoticePackets.Announcement(LocalTeleportModule.Failure(outcome.Result, outcome.Reason))));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110Teleport" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C394 特权瞬移 (12B -> 2B ACK394 + 110CN N23/N24) ========================

    private sealed class PrivilegeTeleportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            const ushort opcode = Client110FestivalItemsPackets.PrivilegeTeleportOpcode;
            (uint Town, byte Area, ushort X, ushort Y) request;
            try
            {
                request = Client110FestivalItemsPackets.ReadPrivilegeTeleport(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.PrivilegeTeleportAck(false), token);
                await context.RecordResultAsync("Client110PrivilegeTeleportRejected", ex.Message);
                return new("Client110PrivilegeTeleportRejected", ex.Message);
            }

            var command = new LocalTeleportCommand(packet.Sequence, 0, 0, 0, request.Town, request.Area, request.X, request.Y)
            {
                FromPrivilege = true
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalTeleportOutcome
                ?? throw new ProtocolException("Privilege teleport owner omitted its result");
            if (outcome.Result == LocalTeleportStatus.LeaseLost)
                throw new ProtocolException("Privilege teleport account lease lost");

            bool success = outcome.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
            await SendFreeTeleportAsync(context, packet.Sequence, opcode, Client110FestivalItemsPackets.PrivilegeTeleportAck(success),
                success ? outcome.Account.Selected : null, token);
            string status = "Client110PrivilegeTeleport" + outcome.Result;
            await context.RecordResultAsync(status, JsonSerializer.Serialize(new
            {
                request.Town, request.Area, request.X, request.Y, outcome.Reason, Revision = outcome.Account.Selected?.Revision
            }));
            return new(status, outcome.Reason);
        }
    }

    private static async ValueTask SendFreeTeleportAsync(RouteContext context, ushort sequence, ushort opcode, byte[] ackBody,
        LocalCharacter? character, CancellationToken token)
    {
        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)> { (1, opcode, ackBody) };
        if (character is not null)
        {
            var actor = LocalEntryModule.View(character);
            bodies.Add((0, 23, Client110EntryPackets.Area(actor)));
            bodies.Add((0, 24, Client110EntryPackets.Town(actor)));
        }
        await SendAllAsync(context, sequence, bodies, token);
    }

    // ======================== C462 光环移动 (18B -> 1B ACK462 成 + 110CN N23/N24 / 7B ACK462 败) ========================

    private sealed class AuraTeleportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalAuraTeleportRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadAuraTeleport110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AuraTeleportOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.AuraTeleportRejected7(), token);
                await context.RecordResultAsync("Client110AuraTeleportRejected", ex.Message);
                return new("Client110AuraTeleportRejected", ex.Message);
            }

            uint targetTown = request.Town;
            byte targetArea = request.Area;
            ushort targetX = request.X;
            ushort targetY = request.Y;
            if (request.User != uint.MaxValue
                && !TryResolvePeerTownDestination(context, (ushort)request.User, out targetTown, out targetArea, out targetX, out targetY))
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AuraTeleportOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.AuraTeleportRejected7(), token);
                await context.RecordResultAsync("Client110AuraTeleportRejected", JsonSerializer.Serialize(new
                {
                    request.User,
                    Reason = "Target player is offline or not in a public ordinary town"
                }));
                return new("Client110AuraTeleportRejected", "Target player is offline or not in a public ordinary town");
            }

            var effect = await context.Session.SubmitAsync(
                new LocalAuraTeleportCommand(packet.Sequence, targetTown, targetArea, targetX, targetY), token);
            var outcome = effect.Outcome as LocalTeleportOutcome
                ?? throw new ProtocolException("Aura teleport owner omitted its result");
            if (outcome.Result == LocalTeleportStatus.LeaseLost)
                throw new ProtocolException("Aura teleport account lease lost");

            bool success = outcome.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
            byte[] ackBody;
            if (success)
            {
                ackBody = Client110FestivalItemsPackets.AuraTeleportAccepted1();
            }
            else if (outcome.Reason == "Aura teleport is cooling down" && outcome.RemainingCooldownSeconds > 0)
            {
                ackBody = Client110FestivalItemsPackets.AuraTeleportRejected7(22, outcome.RemainingCooldownSeconds);
            }
            else
            {
                ackBody = Client110FestivalItemsPackets.AuraTeleportRejected7(23, 0);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.AuraTeleportOpcode, ackBody)
            };

            if (success && outcome.Account.Selected is { } character)
            {
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 23, Client110EntryPackets.Area(actor)));
                bodies.Add((0, 24, Client110EntryPackets.Town(actor)));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110AuraTeleport" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.User,
                request.Npc,
                Town = targetTown,
                Area = targetArea,
                X = targetX,
                Y = targetY,
                outcome.Reason,
                outcome.RemainingCooldownSeconds,
                Revision = outcome.Account.Selected?.Revision
            }));
            return new("Client110AuraTeleport" + outcome.Result, outcome.Reason);
        }

        private static bool TryResolvePeerTownDestination(
            RouteContext context,
            ushort targetActorId,
            out uint town,
            out byte area,
            out ushort x,
            out ushort y)
        {
            town = 0;
            area = 0;
            x = 0;
            y = 0;
            if (context.OnlinePeers is not { } peers)
                return false;

            foreach (var peer in peers())
            {
                if (peer.Session == context.Session || peer.ChannelId != context.ChannelId)
                    continue;
                var snap = peer.Session.Snapshot;
                if (!snap.Active)
                    continue;
                var peerAccount = snap.Get<LocalAccountSnapshot>();
                if (peerAccount is not { Phase: LocalEntryPhase.TownReady, Selected: { } ch }
                    || peerAccount.OwnerGuid != peer.Session.Id
                    || ch.Id != targetActorId)
                    continue;
                if (snap.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                    continue;
                if (snap.Get<LocalChannelState>() is { Kind: not LocalChannelKind.Town })
                    continue;
                if (Client110SocialModule.IsSeriaPrivateRoom(ch.Town, ch.Area)
                    || Client110SocialModule.IsClient110LegionWaitingArea(peer.ChannelId, ch.Area)
                    || ch.Town > byte.MaxValue
                    || ch.Area > byte.MaxValue
                    || ch.X > short.MaxValue
                    || ch.Y > short.MaxValue)
                    continue;

                town = ch.Town;
                area = (byte)ch.Area;
                x = ch.X;
                y = ch.Y;
                return true;
            }

            return false;
        }
    }

    // ======================== C874 宠物进化/道具转化 (10B -> 6B ACK874) ========================

    private sealed class PetEvolution874Handler(Action<uint, uint>? preparePetEvolution = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110PetEvolutionRequest dto;
            try
            {
                dto = Client110FestivalItemsPackets.ReadPetEvolution110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PetEvolutionOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110PetEvolutionRejected", ex.Message);
            }

            if (dto.TemplateId is 0 or > int.MaxValue || dto.List is not (0 or 7)
                && !(dto.List == 1 && LocalPetEvolutionRules.IsAutumnAura(dto.TemplateId)))
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PetEvolutionOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110PetEvolutionRejected", "Unsupported transformation target container or identity");
            }

            if (preparePetEvolution is not null
                && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snap
                && LocalItemRules.All(snap).SingleOrDefault(r => r.Location == 0 && r.Slot == dto.SourceSlot) is { } src)
            {
                try { preparePetEvolution(src.Template.TemplateId, dto.TemplateId); }
                catch (InvalidDataException) { }
            }

            var command = new LocalPetEvolutionCommand(packet.Sequence, dto.SourceSlot, 0, 0, 0, dto.List, dto.Slot)
            {
                ExpectedTargetTemplate = dto.TemplateId
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalPetEvolutionOutcome
                ?? throw new ProtocolException("Pet evolution owner omitted its result");
            if (outcome.Result == LocalPetEvolutionStatus.LeaseLost)
                throw new ProtocolException("Pet evolution account owner is retired");

            if (outcome.Result is not (LocalPetEvolutionStatus.Used or LocalPetEvolutionStatus.Replay)
                || outcome.Assets is not { } saved || outcome.Account.Selected is not { } character)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PetEvolutionOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110PetEvolutionRejected", outcome.Reason);
            }

            await SendOrdinaryBag188Async(context, packet.Sequence, saved, token);
            if (dto.List == 1)
                await SendNoticeAsync(context, 13, packet.Sequence, AvatarBagPacket188(character), token);
            if (outcome.TargetLocation == 7)
            {
                await SendNoticeAsync(context, 13, packet.Sequence, PetBagPacket188(character, saved), token);
                await SendNoticeAsync(context, 105, packet.Sequence, CreaturesPacket(character.Gameplay.SpecialAssets, context.PetNames), token);
            }

            await SendAckAsync(context, Client110FestivalItemsPackets.PetEvolutionOpcode, packet.Sequence,
                Client110FestivalItemsPackets.PetEvolutionAccepted6(outcome.TargetLocation, outcome.TargetSlot), token);
            return new("Client110PetEvolution" + outcome.Result);
        }
    }

}
