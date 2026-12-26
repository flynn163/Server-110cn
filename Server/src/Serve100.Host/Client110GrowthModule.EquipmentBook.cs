using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN「装备之力魔法书」（NPC 100001774）全套新增与升级协议路由模块：
/// - C2134 105→110 仙界装备升神 (7B / 3B)
/// - C1721 装备铭刻 &amp; 融合升级/贴膜升神 (9B / 3B)
/// - C1738 110CN 装备融合 &amp; 星辰赋予 (9B / 4B!)
/// - C1739 110CN 装备分离 &amp; 星辰提炼 (15B / 4B!)
/// - C1740 110CN 融合属性变更 (1B / 3B)
/// - C2074 巴卡尔融合武器制作 (9B / 3B)
/// - C2075 巴卡尔融合武器第 1/2 条属性变更 (1B / 3B)
/// - C2091 巴卡尔融合武器龙焰洗练 (8B / 3B)
/// - C2092 巴卡尔融合武器龙焰结果保留/应用 (1B / 3B)
/// - C1903 巴卡尔融合武器龙焰自动连洗 (7B / 9B!)
/// </summary>
public static partial class Client110GrowthModule
{
    private static void RegisterEquipmentBookHandlers(
        Dictionary<ushort, IFrameHandler> handlers,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false)
    {
        handlers[Client110EquipmentBookPackets.SeonUpgradeOpcode] = new SeonUpgrade2134Handler(quests, unlockSpecialChannelQuests);
        handlers[Client110EquipmentBookPackets.CarvingOpcode] = new Carving1721Handler();
        handlers[Client110EquipmentBookPackets.FusionOpcode] = new Fusion1738Handler(quests, unlockSpecialChannelQuests);
        handlers[Client110EquipmentBookPackets.SeparationOpcode] = new Separation1739Handler();
        handlers[Client110EquipmentBookPackets.FusionRerollOpcode] = new FusionReroll1740Handler();
        handlers[Client110EquipmentBookPackets.BakalWeaponCraftOpcode] = new BakalWeaponCraft2074Handler(quests, unlockSpecialChannelQuests);
        handlers[Client110EquipmentBookPackets.BakalWeaponOptionChangeOpcode] = new BakalWeaponOptionChange2075Handler(quests, unlockSpecialChannelQuests);
        handlers[Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode] = new BakalWeaponFlameRoll2091Handler();
        handlers[Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode] = new BakalWeaponFlameApply2092Handler(quests, unlockSpecialChannelQuests);
        handlers[Client110EquipmentBookPackets.BakalAutoRollOpcode] = new BakalWeaponAutoRoll1903Handler(quests, unlockSpecialChannelQuests);
    }

    // ======================== C2134 105→110 仙界装备升神 ========================

    private sealed class SeonUpgrade2134Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SeonUpgradeRequest req;
            try { req = Client110EquipmentBookPackets.ReadSeonUpgrade110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.SeonUpgradeOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110SeonUpgradeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalClient110SeonUpgradeCommand(packet.Sequence, req.TargetList, req.TargetSlot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Seon upgrade owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Seon upgrade account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.SeonUpgradeOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110SeonUpgradeRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            bodies.Add((1, Client110EquipmentBookPackets.SeonUpgradeOpcode,
                Client110EquipmentBookPackets.SeonUpgradeAccepted7((ushort)applied.ResultSlot, applied.ResultItemId)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 6), token, unlockSpecialChannelQuests);
            return new("Client110SeonUpgradeSucceeded");
        }
    }

    // ======================== C1721 铭刻 & 融合升级 (贴膜升神) ========================

    private sealed class Carving1721Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110CarvingRequest req;
            try { req = Client110EquipmentBookPackets.ReadCarving110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.CarvingOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110CarvingRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110CarvingOrFusionUpgradeCommand(
                packet.Sequence, req.CarvingType, req.SourceSlot, req.SourceItemId, req.TargetSlot, req.TargetItemId,
                req.KeepFlag0, req.KeepFlag1, req.KeepFlag2, req.CostType, req.SourceList, req.TargetList, req.PortableTemplateId), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Carving/fusion-upgrade owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Carving/fusion-upgrade account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.CarvingOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110CarvingRejected", outcome.Reason);
            }

            byte primaryList = applied.ResultList;
            ushort primarySlot = (ushort)applied.ResultSlot;
            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, primaryList, primarySlot);
            // 铭刻若源槽也在穿戴栏（且不同于结果槽），额外下发源穿戴槽刷新
            if (req.CarvingType != 2 && req.SourceList == 3 && (primaryList != 3 || req.SourceSlot != primarySlot) && outcome.Account.Selected is { } ch)
            {
                var wornSrc = assets.Worn.SingleOrDefault(r => r.Slot == req.SourceSlot);
                bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                    req.SourceSlot, wornSrc is null ? null : LocalAssetsModule.ItemView(wornSrc))));
                if (primaryList != 3)
                {
                    bodies.Add((0, 2, LocalActorProjection.Mode1(context, LocalEntryModule.View(ch), true, assets)));
                    foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(ch, assets))
                        bodies.Add((0, wornOpcode, wornBody));
                }
            }
            bodies.Add((1, Client110EquipmentBookPackets.CarvingOpcode,
                Client110EquipmentBookPackets.CarvingAccepted9(req.CarvingType, primarySlot, applied.ResultItemId, primaryList)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new(req.CarvingType == 2 ? "Client110FusionUpgradeSucceeded" : "Client110CarvingSucceeded");
        }
    }

    // ======================== C1738 110CN 融合 & 星辰赋予 (失败必须 4B!) ========================

    private sealed class Fusion1738Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110FusionRequest req;
            try { req = Client110EquipmentBookPackets.ReadFusion110(packet.Body); }
            catch (ProtocolException ex)
            {
                byte mistFlag = packet.Body.Length >= 19 ? packet.Body[18] : (byte)0;
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.FusionOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.FusionRejected4(19, mistFlag), token);
                return new("Client110FusionRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110FusionCommand(
                packet.Sequence, req.TargetSlot, req.TargetItemId, req.TargetList,
                req.MaterialSlot, req.MaterialItemId, req.MaterialList, req.ExtraParam, req.IsMistGearFlag), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Fusion owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Fusion account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.FusionOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.FusionRejected4(outcome.ErrorCode, req.IsMistGearFlag), token);
                return new("Client110FusionRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            if (req.MaterialList == 3 && (req.TargetList != 3 || req.MaterialSlot != req.TargetSlot))
            {
                var wornMat = assets.Worn.SingleOrDefault(r => r.Slot == req.MaterialSlot);
                bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                    req.MaterialSlot, wornMat is null ? null : LocalAssetsModule.ItemView(wornMat))));
            }
            bodies.Add((1, Client110EquipmentBookPackets.FusionOpcode,
                Client110EquipmentBookPackets.FusionAccepted9(req.TargetSlot, applied.ResultItemId, req.TargetList, req.IsMistGearFlag)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 12), token, unlockSpecialChannelQuests);
            return new("Client110FusionSucceeded");
        }
    }

    // ======================== C1739 110CN 分离 & 星辰提炼 (失败必须 4B!) ========================

    private sealed class Separation1739Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SeparationRequest req;
            try { req = Client110EquipmentBookPackets.ReadSeparation110(packet.Body); }
            catch (ProtocolException ex)
            {
                byte mistFlag = packet.Body.Length >= 8 ? packet.Body[7] : (byte)0;
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.SeparationOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.SeparationRejected4(19, mistFlag), token);
                return new("Client110SeparationRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110SeparationCommand(
                packet.Sequence, req.TargetSlot, req.TargetItemId, req.TargetList, req.IsMistGearFlag), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Separation owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Separation account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.SeparationOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.SeparationRejected4(outcome.ErrorCode, req.IsMistGearFlag), token);
                return new("Client110SeparationRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            bodies.Add((1, Client110EquipmentBookPackets.SeparationOpcode,
                Client110EquipmentBookPackets.SeparationAccepted15(
                    req.TargetSlot, applied.ResultItemId, req.TargetList,
                    applied.ReturnSlot, applied.ReturnItemId, req.IsMistGearFlag)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110SeparationSucceeded");
        }
    }

    // ======================== C1740 融合属性变更 ========================

    private sealed class FusionReroll1740Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110FusionRerollRequest req;
            try { req = Client110EquipmentBookPackets.ReadFusionReroll110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.FusionRerollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110FusionRerollRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110FusionRerollCommand(
                packet.Sequence, req.TargetSlot, req.TargetList, req.Mode, req.MaterialSlot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Fusion reroll owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Fusion reroll account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.FusionRerollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110FusionRerollRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            bodies.Add((1, Client110EquipmentBookPackets.FusionRerollOpcode, Client110EquipmentBookPackets.FusionRerollAccepted1()));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110FusionRerollSucceeded");
        }
    }

    // ======================== C2074 巴卡尔融合武器制作 ========================

    private sealed class BakalWeaponCraft2074Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalWeaponCraftRequest req;
            try { req = Client110EquipmentBookPackets.ReadBakalWeaponCraft110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponCraftOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110BakalWeaponCraftRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponCraftCommand(
                packet.Sequence, req.WeaponSlot0, req.WeaponSlot1, req.WeaponSlot2,
                req.MaterialSlot0, req.MaterialSlot1, req.MaterialSlot2, req.SelectedTargetIndex), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal weapon craft owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal weapon craft account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponCraftOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110BakalWeaponCraftRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, 0, (ushort)applied.ResultSlot);
            bodies.Add((1, Client110EquipmentBookPackets.BakalWeaponCraftOpcode,
                Client110EquipmentBookPackets.BakalWeaponCraftAccepted9((ushort)applied.ResultSlot, applied.ResultItemId)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 12), token, unlockSpecialChannelQuests);
            return new("Client110BakalWeaponCraftSucceeded");
        }
    }

    // ======================== C2075 巴卡尔融合武器第 1/2 条属性变更 ========================

    private sealed class BakalWeaponOptionChange2075Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalWeaponOptionChangeRequest req;
            try { req = Client110EquipmentBookPackets.ReadBakalWeaponOptionChange110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponOptionChangeOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110BakalWeaponOptionChangeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponOptionChangeCommand(
                packet.Sequence, req.TargetSlot, req.TargetItemId, req.TargetList, req.OptionIndex, req.NewOptionId), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal option change owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal option change account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponOptionChangeOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110BakalWeaponOptionChangeRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            bodies.Add((1, Client110EquipmentBookPackets.BakalWeaponOptionChangeOpcode, Client110EquipmentBookPackets.BakalWeaponOptionChangeAccepted1()));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 13), token, unlockSpecialChannelQuests);
            return new("Client110BakalWeaponOptionChangeSucceeded");
        }
    }

    // ======================== C2091 巴卡尔融合武器龙焰洗练 ========================

    private sealed class BakalWeaponFlameRoll2091Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalWeaponFlameRollRequest req;
            try { req = Client110EquipmentBookPackets.ReadBakalWeaponFlameRoll110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110BakalWeaponFlameRollRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponFlameRollCommand(
                packet.Sequence, req.TargetList, req.WeaponSlot, req.CubeSlot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal flame roll owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal flame roll account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110BakalWeaponFlameRollRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, req.TargetList, req.WeaponSlot);
            bodies.Add((1, Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode,
                Client110EquipmentBookPackets.BakalWeaponFlameRollAccepted8(
                    applied.CandidateOption0, applied.CandidateOption1, applied.CandidateOption2)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110BakalWeaponFlameRollSucceeded");
        }
    }

    // ======================== C2092 巴卡尔融合武器龙焰结果保留/应用 ========================

    private sealed class BakalWeaponFlameApply2092Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalWeaponFlameApplyRequest req;
            try { req = Client110EquipmentBookPackets.ReadBakalWeaponFlameApply110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(19), token);
                return new("Client110BakalWeaponFlameApplyRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponFlameApplyCommand(
                packet.Sequence, req.TargetSlot, req.TargetItemId, req.ApplyNewOption), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal flame apply owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal flame apply account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110BakalWeaponFlameApplyRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, applied.ResultList, (ushort)applied.ResultSlot);
            bodies.Add((1, Client110EquipmentBookPackets.BakalWeaponFlameApplyOpcode, Client110EquipmentBookPackets.BakalWeaponFlameApplyAccepted1()));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 13), token, unlockSpecialChannelQuests);
            return new("Client110BakalWeaponFlameApplySucceeded");
        }
    }

    // ======================== C1903 巴卡尔武器龙焰自动连洗 (失败必须 9B!) ========================

    private sealed class BakalWeaponAutoRoll1903Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalWeaponAutoRollRequest req;
            try { req = Client110EquipmentBookPackets.ReadBakalWeaponAutoRoll110(packet.Body); }
            catch (ProtocolException ex)
            {
                byte st = packet.Body.Length >= 1 ? packet.Body[0] : (byte)1;
                byte kd = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalAutoRollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.BakalWeaponAutoRollRejected9(19, st, kd), token);
                return new("Client110BakalAutoRollRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110BakalWeaponAutoRollCommand(
                packet.Sequence, req.SubType, req.Kind, req.WeaponSlot, req.WeaponList, req.CubeSlot, req.TargetOptionIds), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Bakal auto-roll owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Bakal auto-roll account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110EquipmentBookPackets.BakalAutoRollOpcode, packet.Sequence,
                    Client110EquipmentBookPackets.BakalWeaponAutoRollRejected9(outcome.ErrorCode, req.SubType, req.Kind), token);
                return new("Client110BakalAutoRollRejected", outcome.Reason);
            }

            // C1903(subType=1, kind=2) 仅消耗 1 个龙焰晶体，不覆写武器 Raw119；
            // 仅投影晶体消耗增量，随后必须下发 ACK2091(8B) 驱动 0x60d 右侧「变更后属性」与双应用按钮启用，
            // 并下发 ACK1903(7B) 闭环客户端 C1903 事务队列。
            var bodies = BuildEquipmentGrowthProjection(context, outcome.Account.Selected, before, assets, 0, req.CubeSlot);
            bodies.Add((1, Client110EquipmentBookPackets.BakalWeaponFlameRollOpcode,
                Client110EquipmentBookPackets.BakalWeaponFlameRollAccepted8(
                    applied.CandidateOption0, applied.CandidateOption1, applied.CandidateOption2)));
            bodies.Add((1, Client110EquipmentBookPackets.BakalAutoRollOpcode,
                Client110EquipmentBookPackets.BakalWeaponAutoRollAccepted7(req.SubType, req.Kind, applied.AutoRollValue)));
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 13), token, unlockSpecialChannelQuests);
            return new("Client110BakalAutoRollSucceeded");
        }
    }
}
