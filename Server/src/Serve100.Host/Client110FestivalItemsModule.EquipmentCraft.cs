using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110FestivalItemsModule
{
    // ======================== 110CN 装备打造按需预热辅助 ========================

    private static bool TryPrepareCraftItems(
        RouteContext context,
        Action<IEnumerable<uint>>? prepareCraft,
        IEnumerable<uint> itemIds,
        CancellationToken token)
    {
        if (prepareCraft is null) return true;
        var distinct = itemIds.Where(id => id is > 0 and < uint.MaxValue).Distinct().ToArray();
        if (distinct.Length == 0) return true;
        try
        {
            token.ThrowIfCancellationRequested();
            prepareCraft(distinct);
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return false;
        }
    }

    private static List<uint> CollectOwnedCraftIds(
        RouteContext context,
        byte targetList,
        ushort targetSlot,
        short materialSlot = -1,
        short protectionSlot = -1,
        byte sourceList = 0,
        ushort sourceSlot = ushort.MaxValue,
        int portableTemplateId = -1)
    {
        var ids = new List<uint>();
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null) return ids;
        var rows = LocalItemRules.All(assets);
        if (rows.FirstOrDefault(r => r.Location == targetList && r.Slot == targetSlot) is { } target)
        {
            ids.Add(target.Template.TemplateId);
            if (target.Attributes.Amalgamation is { } fusion)
                ids.Add(fusion.SourceTemplateId);
        }
        if (materialSlot >= 0 && rows.FirstOrDefault(r => r.Location == 0 && r.Slot == materialSlot) is { } material)
            ids.Add(material.Template.TemplateId);
        if (protectionSlot >= 0 && rows.FirstOrDefault(r => r.Location == 0 && r.Slot == protectionSlot) is { } protection)
            ids.Add(protection.Template.TemplateId);
        if (sourceSlot != ushort.MaxValue && rows.FirstOrDefault(r => r.Location == sourceList && r.Slot == sourceSlot) is { } source)
        {
            ids.Add(source.Template.TemplateId);
            if (source.Attributes.Amalgamation is { } sourceFusion)
                ids.Add(sourceFusion.SourceTemplateId);
        }
        if (portableTemplateId >= 0 && rows.Any(r => r.Location == 0 && r.Template.TemplateId == (uint)portableTemplateId))
            ids.Add((uint)portableTemplateId);
        return ids;
    }

    // ======================== C272 春节宝珠/装备/宠物附魔 ========================

    private sealed class BeadEnchantHandler(
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEquipmentBeadRequest bead;
            try
            {
                bead = Client110FestivalItemsPackets.ReadBead110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110BeadEnchantRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, bead.TargetList, bead.TargetSlot,
                    sourceList: bead.SourceList, sourceSlot: bead.SourceSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110BeadEnchantRejected", "Equipment enchant resource preparation failed");
                }
            }

            if (bead.TargetList == 7 || (bead.TargetList == 3 && bead.TargetSlot == 26))
            {
                var petEffect = await context.Session.SubmitAsync(
                    new LocalPetEnchantCommand(packet.Sequence, bead.TargetList, bead.TargetSlot, bead.SourceList, bead.SourceSlot, bead.Selection), token);
                var petOutcome = petEffect.Outcome as LocalPetEnchantOutcome
                    ?? throw new ProtocolException("Pet enchant owner omitted its result");
                if (petOutcome.Result == LocalPetEnchantStatus.LeaseLost)
                    throw new ProtocolException("Pet enchant owner is retired");

                if (petOutcome.Result is not (LocalPetEnchantStatus.Used or LocalPetEnchantStatus.Replay)
                    || petOutcome.Assets is not { } petAssets || petOutcome.Account.Selected is not { } petCharacter)
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110PetEnchantRejected", petOutcome.Reason);
                }

                await SendOrdinaryBag188Async(context, packet.Sequence, petAssets, token);
                if (bead.TargetList == 7)
                    await SendNoticeAsync(context, 13, packet.Sequence, PetBagPacket188(petCharacter, petAssets), token);
                else
                {
                    await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, LocalEntryModule.View(petCharacter), true), token);
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, petCharacter, petAssets, token, includePet: true);
                }

                await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                    LocalEquipmentCraftPackets.BeadSucceeded(bead.TargetList, bead.TargetSlot), token);
                if (petOutcome.Result == LocalPetEnchantStatus.Used)
                    await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                        context, packet.Sequence, quests, LocalQuestsRules.IsClient110EnchantQuest, token, unlockSpecialChannelQuests);
                return new("Client110PetEnchant" + petOutcome.Status);
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Enchant, bead.TargetList, bead.TargetSlot, 0,
                SourceList: bead.SourceList, SourceSlot: bead.SourceSlot, Selection: bead.Selection);
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Enchant owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Equipment crafting account owner is retired");

            if (outcome.Result is null || outcome.Assets is not { } assets || outcome.Account.Selected is not { } character)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110BeadEnchantRejected", outcome.Reason);
            }

            await SendOrdinaryBag188Async(context, packet.Sequence, assets, token);
            var actorView = LocalEntryModule.View(character);
            if (bead.TargetList == 3 && bead.TargetSlot == 12)
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode0(context, actorView), token);
            await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, actorView, true), token);
            await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, character, assets, token);

            await SendAckAsync(context, Client110FestivalItemsPackets.BeadEnchantOpcode, packet.Sequence,
                LocalEquipmentCraftPackets.BeadSucceeded(bead.TargetList, bead.TargetSlot), token);
            if (!outcome.Replayed)
                await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                    context, packet.Sequence, quests, LocalQuestsRules.IsClient110EnchantQuest, token, unlockSpecialChannelQuests);
            return new("Client110BeadEnchantCrafted");
        }
    }


    // ======================== C26 装备分解 ========================

    private sealed class DisassembleHandler(Func<LocalBattlePassDefinition?>? battlePass, ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalDisassemblyRequest dis;
            try
            {
                dis = Client110FestivalItemsPackets.ReadDisassembly110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.DisassembleOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(4), token);
                return new("Client110DisassembleRejected", ex.Message);
            }

            if (dis.List == LocalWeiyangAssetRules.OddInventory && context.Client110Bridge)
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C26", unlockSpecialChannelQuests);
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var beforeGameplay = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay;
            var command = new LocalDisassembleCommand(packet.Sequence, dis.List, dis.ToolSlot, dis.Npc, dis.Slots.ToImmutableArray())
            {
                Body = dis.List == LocalWeiyangAssetRules.OddInventory
                    ? ImmutableArray.Create(packet.Body[..(8 + 2 * dis.Slots.Length)])
                    : ImmutableArray.Create(packet.Body.ToArray()),
                AllowClient110PetArtifacts = dis.List == 7
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Disassembly owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Disassembly account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.DisassembleOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.Error), token);
                return new("Client110Disassemble" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Disassembly omitted its committed assets");
            // 110CN ACK26 routes native piece IDs through RVA 333E450 to a separate display vector; FFFF is a placeholder, not the classifier. N1140 is the authoritative ledger.
            await SendAckAsync(context, Client110FestivalItemsPackets.DisassembleOpcode, packet.Sequence,
                LocalCommercePackets.Disassembled(dis.List, dis.ToolSlot, dis.Slots,
                    outcome.Grants.Select(g => (g.Slot, g.TemplateId, g.Granted)).Concat(outcome.EpicPieceGrants.OrderBy(p=>p.Key).Select(p=>(ushort.MaxValue,p.Key,checked((uint)p.Value)))).ToArray()), token);
            if(!outcome.EpicPieceGrants.IsEmpty)await SendNoticeAsync(context,LocalEpicBookPackets.Opcode,packet.Sequence,LocalEpicBookPackets.Snapshot(assets.EpicPieces),token);
            await ProjectDisassemblyAsync(context,packet.Sequence,dis.List,beforeAssets,beforeGameplay,assets,outcome,battlePass,token);
            return new("Client110Disassemble" + outcome.Result);
        }
    }

    // The launcher has no pending in-game C26. Only a native request receives ACK26.
    internal static async Task ProjectDisassemblyAsync(RouteContext context, ushort sequence, byte list,
        LocalAssetsSnapshot? beforeAssets, LocalGameplayProfile? beforeGameplay, LocalAssetsSnapshot assets,
        LocalCommerceOutcome outcome, Func<LocalBattlePassDefinition?>? battlePass, CancellationToken token)
    {
        await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, sequence, beforeAssets, assets, token);
        await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, beforeAssets, assets, token,
            force: outcome.Grants.Any(g => g.Location == LocalItemRules.CommonInventoryLocation));
        await Client110AssetsSkillsModule.ProjectWeiyangInventoryChanges110Async(context, sequence, beforeAssets, assets, token);
        if (list == 7 && outcome.Account.Selected is { } character)
            await Client110AssetsSkillsModule.ProjectPetBagAndCreatures110Async(context, sequence, character, assets, token);
        var afterGameplay = outcome.Account.Selected?.Gameplay;
        if (LocalCustomOptionCollectionRules.HasChanged(beforeGameplay, afterGameplay))
        {
            await SendNoticeAsync(context, Client110GrowthPackets.CustomOptionCollectionNoticeOpcode, sequence,
                Client110GrowthPackets.CustomOptionCollectionNotice(
                    LocalCustomOptionCollectionRules.ToNoticeGroups(afterGameplay)), token);
        }
        if (beforeAssets?.Premium.BattlePass != assets.Premium.BattlePass
            && battlePass?.Invoke() is { } passDefinition)
        {
            await Client110MallGiftModule.ProjectBattlePass110Async(context, sequence, outcome.Account, passDefinition, token);
        }
    }

    // ======================== C430 装备锻造 ========================

    private static int ResolveGuildCraftRateBonusBasisPoints(RouteContext context, LocalEquipmentCraftMethod method)
    {
        if (!context.Client110Bridge || Client110GuildRuntimeBridge.GuildExtStore is not { } extStore)
            return 0;
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Selected: { Gameplay.Guild: { Id: > 0 } guild } actor })
            return 0;
        return extStore.GetActiveCraftSuccessBonusBasisPoints(guild.Id, actor.Id, method, DateTimeOffset.UtcNow);
    }

    private sealed class Forge430Handler(
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEquipmentForgeRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadForge110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.ForgeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110ForgeRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, req.List, req.Slot, materialSlot: req.MaterialSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.ForgeOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110ForgeRejected", "Forge resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Forge, req.List, req.Slot, req.TemplateId,
                req.MaterialSlot, DisplayName: req.DisplayName, Mode: req.Mode)
            {
                AllowClient110ForgeModes = true,
                GuildRateBonusBasisPoints = ResolveGuildCraftRateBonusBasisPoints(context, LocalEquipmentCraftMethod.Forge)
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Forge owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Forge account owner is retired");

            if (outcome.Result is not { } craftResult || outcome.Assets is null)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.ForgeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110ForgeRejected", outcome.Reason);
            }

            // 110CN DNF.exe 0x1444d7a60 (ACK430) 对 Mode=0/1/2 统一消费相同的 13B 布局；
            // 固定锻造券(0x142e920f2)在 110CN 发 Mode=0 且可跨级(+0->+7)，不可走要求 +1 步进的 Forged()。
            bool isStepForge = req.Mode == 0 && craftResult.NewLevel == (craftResult.Succeeded ? craftResult.PreviousLevel + 1 : craftResult.PreviousLevel);
            byte[] ack = isStepForge
                ? LocalEquipmentCraftPackets.Forged(req.List, req.Slot, craftResult.MaterialSlot, craftResult.MaterialRemaining, craftResult.PreviousLevel, craftResult.Succeeded, craftResult.NewLevel)
                : Client110FestivalItemsPackets.ForgedRandomTicket(req.List, req.Slot, craftResult.MaterialSlot, craftResult.MaterialRemaining, craftResult.PreviousLevel, craftResult.NewLevel, craftResult.Succeeded);

            await SendCraftAckAndDelta188Async(context, Client110FestivalItemsPackets.ForgeOpcode, packet.Sequence, command, outcome, ack, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, LocalQuestsRules.IsClient110UpgradeItemSeparateQuest, token, unlockSpecialChannelQuests);
            return new("Client110ForgeCrafted");
        }
    }

    // ======================== C80 强化/增幅/安全打造/券 (37B ACK80) ========================

    private const uint SafeReinforceMaterialId = 10327281u;        // 炉岩核
    private const uint SafeReinforceReplaceMaterialId = 10327284u; // 浓缩炉岩核
    private const uint SafeAmplifyMaterialId = 10327282u;          // 协调结晶体
    private const uint SafeAmplifyReplaceMaterialId = 10327285u;   // 闪耀的协调结晶体

    private sealed class Upgrade80Handler(
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110UpgradeRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadUpgrade110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.UpgradeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110UpgradeRejected", ex.Message);
            }

            var b = req.Base;
            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, b.List, b.Slot, materialSlot: b.MaterialSlot, protectionSlot: b.ProtectionSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.UpgradeOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110UpgradeRejected", "Upgrade resource preparation failed");
                }
            }
            uint materialTemplateId = 0;
            if (b.MaterialSlot >= 0 && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } currentAssets)
            {
                materialTemplateId = LocalItemRules.All(currentAssets)
                    .FirstOrDefault(r => r.Location == 0 && r.Slot == b.MaterialSlot)?.Template.TemplateId ?? 0u;
            }
            bool isSafeReinforce = b.Method == 20
                || (b.Method == 2 && b.MaterialSlot < 0)
                || (b.Method is 0 or 2 && materialTemplateId is SafeReinforceMaterialId or SafeReinforceReplaceMaterialId);
            bool isSafeAmplify = b.Method == 21
                || (b.Method == 1 && materialTemplateId is SafeAmplifyMaterialId or SafeAmplifyReplaceMaterialId);
            bool safeUpgrade = isSafeReinforce || isSafeAmplify;
            bool useReplaceMaterial = safeUpgrade && (req.ExtraTail == 1
                || materialTemplateId is SafeReinforceReplaceMaterialId or SafeAmplifyReplaceMaterialId);

            var method = isSafeReinforce ? LocalEquipmentCraftMethod.Reinforce
                : isSafeAmplify ? LocalEquipmentCraftMethod.Amplify
                : b.Method switch
                {
                    0 => LocalEquipmentCraftMethod.Reinforce,
                    1 => LocalEquipmentCraftMethod.Amplify,
                    _ => LocalEquipmentCraftMethod.Ticket
                };
            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, method, b.List, b.Slot, b.TemplateId, b.MaterialSlot, b.ProtectionSlot,
                b.Npc, b.NpcMaterialSlot, DisplayName: b.DisplayName)
            {
                RawMethod = b.Method,
                SafeUpgrade = safeUpgrade,
                UseReplaceMaterial = useReplaceMaterial,
                GuildRateBonusBasisPoints = ResolveGuildCraftRateBonusBasisPoints(context, method)
            };

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Upgrade owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Upgrade account owner is retired");

            if (outcome.Result is not { } craftResult || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.UpgradeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110UpgradeRejected", outcome.Reason);
            }

            byte wireMethod = safeUpgrade && b.Method is 2 or 20 or 21
                ? b.Method
                : command.Method switch
                {
                    LocalEquipmentCraftMethod.Reinforce => (byte)0,
                    LocalEquipmentCraftMethod.Amplify => (byte)1,
                    LocalEquipmentCraftMethod.Ticket => command.RawMethod,
                    _ => (byte)0
                };
            short protectionSlot = craftResult.ConsumedProtectionSlot ?? -1;
            uint protectionRemaining = protectionSlot < 0
                ? 0u
                : LocalItemRules.All(assets).SingleOrDefault(row => row.Location == 0 && row.Slot == protectionSlot)?.Count ?? 0u;
            LocalEquipmentUpgradeReward[] destroyRewards = [];
            if (craftResult.ResultCode == 3
                && assets.Receipts.TryGetValue($"equipment-craft:{assets.CharacterId}:{assets.Revision}", out var receipt))
            {
                destroyRewards = receipt.Grants
                    .Select(grant => new LocalEquipmentUpgradeReward(checked((short)grant.Slot), grant.TemplateId, grant.Granted))
                    .ToArray();
            }

            var view = new LocalEquipmentUpgradeView(
                wireMethod, command.List, command.Slot, craftResult.MaterialSlot, craftResult.MaterialRemaining,
                -1, 0, craftResult.PreviousLevel, craftResult.ResultCode, craftResult.NewLevel)
            {
                ProtectionSlot = protectionSlot,
                ProtectionRemaining = protectionRemaining,
                Rewards = destroyRewards
            };

            byte[] ack37 = Client110FestivalItemsPackets.UpgradeAccepted37(view);
            await SendCraftAckAndDelta188Async(context, Client110FestivalItemsPackets.UpgradeOpcode, packet.Sequence, command, outcome, ack37, token);
            if (command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Ticket)
            {
                await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                    context, packet.Sequence, quests, LocalQuestsRules.IsClient110UpgradeItemQuest, token, unlockSpecialChannelQuests);
            }
            return new("Client110UpgradeCrafted");
        }
    }

    // ======================== C204 异界气息净化书 / 清除卷轴 (12B -> 12B ACK204) ========================

    private sealed class Purify204Handler(Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110PurifyRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadPurify110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PurifyOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(17), token);
                return new("Client110PurifyRejected", ex.Message);
            }

            if (req.TargetSlot < 0 || req.MaterialSlot < 0)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PurifyOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(17), token);
                return new("Client110PurifyRejected", "Negative purify target or material slot");
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, 0, checked((ushort)req.TargetSlot), materialSlot: req.MaterialSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.PurifyOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(17), token);
                    return new("Client110PurifyRejected", "Purify resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Ticket, 0, checked((ushort)req.TargetSlot),
                req.TargetItemId, req.MaterialSlot, DisplayName: "");

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Purify owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Purify account owner is retired");

            if (outcome.Result is not { } craftResult || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.PurifyOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 17), token);
                return new("Client110PurifyRejected", outcome.Reason);
            }

            var target = LocalItemRules.All(assets).SingleOrDefault(row => row.Location == 0 && row.Slot == command.Slot);
            byte[] ack = Client110FestivalItemsPackets.PurifyAccepted110(
                craftResult.MaterialSlot,
                craftResult.MaterialRemaining,
                req.TargetSlot,
                target?.Attributes.AmplificationType ?? 0,
                craftResult.AmplificationValue);

            await SendCraftAckAndDelta188Async(context, Client110FestivalItemsPackets.PurifyOpcode, packet.Sequence, command, outcome, ack, token);
            return new("Client110PurifyCrafted");
        }
    }

    // ======================== C205 黄金增幅书/异界净化书 (18B -> 17B/18B ACK205) ========================

    private sealed class AmplifyBook205Handler(Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110AmplifyBookRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadAmplifyBook110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AmplifyBookOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(17), token);
                return new("Client110AmplifyBookRejected", ex.Message);
            }

            if (req.TargetSlot < 0)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AmplifyBookOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(17), token);
                return new("Client110AmplifyBookRejected", "Negative amplify book target slot");
            }

            byte targetList = req.PrefixParam == 3 ? (byte)3 : (byte)0;

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, targetList, checked((ushort)req.TargetSlot), materialSlot: req.BookSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.AmplifyBookOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(17), token);
                    return new("Client110AmplifyBookRejected", "Amplify book resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Ticket, targetList, checked((ushort)req.TargetSlot),
                req.TargetItemId, req.BookSlot, Selection: req.SelectedOption, DisplayName: "")
            {
                RawMethod = req.Action,
                BookAction = req.Action
            };

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Amplify book owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Amplify book account owner is retired");

            if (outcome.Result is not { } craftResult || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AmplifyBookOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 17), token);
                return new("Client110AmplifyBookRejected", outcome.Reason);
            }

            var target = LocalItemRules.All(assets).SingleOrDefault(row => row.Location == targetList && row.Slot == command.Slot);
            byte[] ack = Client110FestivalItemsPackets.AmplifyBookAccepted110(
                req.Action, craftResult.MaterialSlot, craftResult.MaterialRemaining,
                req.TargetSlot, target?.Attributes.AmplificationType ?? 0, craftResult.NewLevel, extraValue: command.List,
                amplifyValue: target?.Attributes.VisibleAmplificationValue ?? craftResult.AmplificationValue);

            await SendCraftAckAndDelta188Async(context, Client110FestivalItemsPackets.AmplifyBookOpcode, packet.Sequence, command, outcome, ack, token);
            return new("Client110AmplifyBookCrafted");
        }
    }

    // ======================== C81 / C1733 / C1826 品质/神话调整箱 ========================

    private sealed class QualityBoxHandler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort targetSlot, sourceSlot, mode = 0, selection = 0;
            uint targetTemplate = 0;
            byte dstList;

            try
            {
                if (opcode == Client110FestivalItemsPackets.MythologySingleQualityBoxOpcode)
                {
                    var req = Client110FestivalItemsPackets.ReadMythologySingleBox110(packet.Body);
                    targetSlot = req.TargetSlot;
                    dstList = req.DestinationList;
                    sourceSlot = req.SourceSlot;
                    selection = req.Option;
                }
                else if (opcode == Client110FestivalItemsPackets.MythologyQualityBoxOpcode)
                {
                    var req = Client110FestivalItemsPackets.ReadMythologyBox110(packet.Body);
                    targetSlot = req.TargetSlot;
                    dstList = req.DestinationList;
                    sourceSlot = req.SourceSlot;
                }
                else
                {
                    var req = Client110FestivalItemsPackets.ReadQualityBox110(packet.Body);
                    targetSlot = req.TargetSlot;
                    targetTemplate = req.TargetTemplate;
                    dstList = req.DestinationList;
                    sourceSlot = req.SourceSlot;
                    mode = req.Mode;
                    selection = req.Mode;
                }
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110QualityBoxRejected", ex.Message);
            }

            if (dstList is not (0 or 3))
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110QualityBoxRejected", $"Unsupported quality box dstList={dstList}");
            }

            bool isResetFamily = opcode != Client110FestivalItemsPackets.QualityBoxOpcode;
            var effect = await context.Session.SubmitAsync(
                new LocalQualityBoxCommand(packet.Sequence, targetSlot, targetTemplate, sourceSlot, mode, opcode, selection)
                {
                    TargetList = dstList
                }, token);
            var outcome = effect.Outcome as LocalQualityBoxOutcome
                ?? throw new ProtocolException("Quality box owner omitted its outcome");
            if (outcome.Result == LocalQualityBoxStatus.LeaseLost)
                throw new ProtocolException("Quality box account owner is retired");

            bool success = outcome.Result is LocalQualityBoxStatus.Used or LocalQualityBoxStatus.Replay;
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (success)
            {
                var applied = outcome.Applied ?? throw new ProtocolException("Quality box omitted committed debit");
                var assets = outcome.Assets ?? throw new ProtocolException("Quality box omitted committed assets");
                var rows = LocalItemRules.All(assets);
                var target = rows.Single(x => x.Location == dstList && x.Slot == targetSlot);
                var source = rows.SingleOrDefault(x => x.Location == 0 && x.Slot == sourceSlot);

                bodies.Add((0, 14, dstList == 3
                    ? Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(targetSlot, LocalAssetsModule.ItemView(target))
                    : Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(target)])));
                if (isResetFamily)
                    bodies.Add((0, 14, SingleSlotDelta188(sourceSlot, source)));

                bodies.Add((1, opcode, isResetFamily
                    ? LocalQualityBoxPackets.MythologyAccepted()
                    : LocalQualityBoxPackets.Accepted(applied.SourceSlot, applied.Remaining)));

                if (!isResetFamily)
                    bodies.Add((0, 14, SingleSlotDelta188(sourceSlot, source)));
                if (dstList == 3 && outcome.Account.Selected is { } character)
                {
                    bodies.Add((0, 2, LocalActorProjection.Mode1(context, LocalEntryModule.View(character), true)));
                    foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                        bodies.Add((0, wornOpcode, wornBody));
                }
            }
            else
            {
                bodies.Add((1, opcode, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110QualityBox" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C201 / C907 / C908 徽章镶嵌与打孔 (5B ACK908) ========================

    private sealed class AvatarEmblemHandler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C201", unlockSpecialChannelQuests);
            Client110AvatarEmblemRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadAvatarEmblem110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.AvatarEmblemOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110EmblemRejected", ex.Message);
            }

            var slots = req.Rows.Select(row => new LocalEmblemSlot(row.Slot, row.Reference, row.Socket)).ToImmutableArray();
            var effect = await context.Session.SubmitAsync(
                new LocalEmblemCommand(packet.Sequence, req.Space, req.Target, req.Reference, slots), token);
            var outcome = effect.Outcome as LocalEmblemOutcome
                ?? throw new ProtocolException("Avatar emblem owner omitted its result");
            if (outcome.Result == LocalEmblemStatus.LeaseLost)
                throw new ProtocolException("Avatar emblem account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var character = outcome.Account.Selected ?? throw new ProtocolException("Avatar emblem omitted character");
                var assets = outcome.Assets ?? throw new ProtocolException("Avatar emblem omitted inventory");
                if (req.Space == 3)
                    bodies.Add((0, 14, AvatarWornPacket188(character)));
                bodies.Add((0, 13, AvatarBagPacket188(character)));
                bodies.Add((1, Client110FestivalItemsPackets.AvatarEmblemOpcode,
                    outcome.Result == LocalEmblemStatus.Used
                        ? LocalEmblemPackets.Accepted(outcome.Remaining.Select(x => new LocalEmblemRemainingView(x.Slot, x.Count)).ToImmutableArray())
                        : Client110FestivalItemsPackets.Rejected3B(19)));
                bodies.Add((0, 13, OrdinaryBagPacket188(assets)));
                if (req.Space == 3)
                {
                    bodies.Add((0, 2, LocalActorProjection.Mode1(context, LocalEntryModule.View(character), true)));
                    foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets, includeAvatars: true))
                        bodies.Add((0, wornOpcode, wornBody));
                }
            }
            else
            {
                bodies.Add((1, Client110FestivalItemsPackets.AvatarEmblemOpcode, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110Emblem" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class EquipmentEmblemHandler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C907", unlockSpecialChannelQuests);
            Client110EquipmentEmblemRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadEquipmentEmblem110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.EquipmentEmblemOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110EquipmentEmblemRejected", ex.Message);
            }

            var slots = req.Rows.Select(row => new LocalEmblemSlot(row.Slot, row.Reference, row.Socket)).ToImmutableArray();
            var command = new LocalEquipmentEmblemCommand(packet.Sequence, req.Target, req.Reference, slots) {
                TargetLocation = req.TargetLocation
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentEmblemOutcome
                ?? throw new ProtocolException("Equipment emblem owner omitted its result");
            if (outcome.Result == LocalEmblemStatus.LeaseLost)
                throw new ProtocolException("Equipment emblem account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var assets = outcome.Assets ?? throw new ProtocolException("Equipment emblem omitted inventory");
                byte[] bag188 = OrdinaryBagPacket188(assets);
                if (req.TargetLocation == 3)
                {
                    var worn = LocalItemRules.All(assets).Single(row => row.Location == 3 && row.Slot == req.Target);
                    bodies.Add((0, 14, Client110AssetsPackets.OrdinaryBagDelta(3, [LocalAssetsModule.ItemView(worn)])));
                }
                else
                    bodies.Add((0, 13, bag188));
                bodies.Add((1, Client110FestivalItemsPackets.EquipmentEmblemOpcode,
                    outcome.Result == LocalEmblemStatus.Used
                        ? LocalEmblemPackets.Accepted(outcome.Remaining.Select(x => new LocalEmblemRemainingView(x.Slot, x.Count)).ToImmutableArray())
                        : Client110FestivalItemsPackets.Rejected3B(19)));
                bodies.Add((0, 13, bag188));
            }
            else
            {
                bodies.Add((1, Client110FestivalItemsPackets.EquipmentEmblemOpcode, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110EquipmentEmblem" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class EquipmentSocketHandler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C908", unlockSpecialChannelQuests);
            (ushort Target, uint Reference, ushort Material) req;
            try
            {
                req = Client110FestivalItemsPackets.ReadEquipmentSocket110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.EquipmentSocketOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110EquipmentSocketRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalEquipmentSocketCommand(packet.Sequence, req.Target, req.Reference, req.Material), token);
            var outcome = effect.Outcome as LocalEquipmentSocketOutcome
                ?? throw new ProtocolException("Equipment socket owner omitted its result");
            if (outcome.Result == LocalEmblemStatus.LeaseLost)
                throw new ProtocolException("Equipment socket account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalEmblemStatus.Used or LocalEmblemStatus.Replay)
            {
                var assets = outcome.Assets ?? throw new ProtocolException("Equipment socket omitted inventory");
                byte[] bag188 = OrdinaryBagPacket188(assets);
                bodies.Add((0, 13, bag188));
                bodies.Add((1, Client110FestivalItemsPackets.EquipmentSocketOpcode,
                    outcome.Result == LocalEmblemStatus.Used
                        ? Client110FestivalItemsPackets.EquipmentSocketAccepted5(req.Target, req.Material)
                        : Client110FestivalItemsPackets.Rejected3B(19)));
                bodies.Add((0, 13, bag188));
            }
            else
            {
                bodies.Add((1, Client110FestivalItemsPackets.EquipmentSocketOpcode, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110EquipmentSocket" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C1538 装备材质转换 (20B -> 1B/3B ACK1538) ========================

    private sealed class Texture1538Handler(
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110TextureRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadTexture110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.TextureChangeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(17), token);
                return new("Client110TextureRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, req.List, req.Slot, portableTemplateId: req.PortableTemplateId)
                    .Concat(new[] { req.AltMaterial0, req.AltMaterial1, req.AltMaterial2 }.Where(id => id != 0));
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.TextureChangeOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(17), token);
                    return new("Client110TextureRejected", "Texture conversion resource preparation failed");
                }
            }

            var requestedMaterials = ImmutableArray.CreateBuilder<uint>(3);
            if (req.AltMaterial0 != 0) requestedMaterials.Add(req.AltMaterial0);
            if (req.AltMaterial1 != 0) requestedMaterials.Add(req.AltMaterial1);
            if (req.AltMaterial2 != 0) requestedMaterials.Add(req.AltMaterial2);
            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Texture, req.List, req.Slot, 0, Selection: req.Texture)
            {
                PortableTemplateId = req.PortableTemplateId,
                RequestedMaterialIds = requestedMaterials.ToImmutable()
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Texture conversion owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Texture conversion account owner is retired");

            if (outcome.Result is null || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.TextureChangeOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 17), token);
                return new("Client110TextureRejected", outcome.Reason);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, 13, OrdinaryBagPacket188(assets))
            };
            if (req.List == 3 && outcome.Account.Selected is { } character)
            {
                bodies.Add((0, 2, LocalActorProjection.Mode1(context, LocalEntryModule.View(character), true)));
                foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                    bodies.Add((0, wornOpcode, wornBody));
            }
            bodies.Add((1, Client110FestivalItemsPackets.TextureChangeOpcode, LocalEquipmentCraftPackets.TextureSucceeded()));

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, LocalQuestsRules.IsClient110ChangeEquipmentTextureQuest, token, unlockSpecialChannelQuests);
            return new("Client110TextureCrafted");
        }
    }

    // ======================== C1722 装备继承 (23B -> 15B ACK1722) ========================

    private sealed class Inheritance1722Handler(
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110InheritanceRequest req;
            try
            {
                req = Client110FestivalItemsPackets.ReadInheritance110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.InheritanceOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110InheritanceRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, req.TargetList, req.TargetSlot,
                    sourceList: req.SourceList, sourceSlot: req.SourceSlot, portableTemplateId: req.PortableTemplateId);
                if (req.CostOptionId > 0) ids.Add((uint)req.CostOptionId);
                ids.Add(LocalClient110GrowthRules.BerylMaterialId);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.InheritanceOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110InheritanceRejected", "Inheritance resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Inheritance, req.TargetList, req.TargetSlot, req.TargetTemplateId,
                SourceList: req.SourceList, SourceSlot: req.SourceSlot)
            {
                MaterialTemplateId = req.SourceTemplateId,
                PortableTemplateId = req.PortableTemplateId,
                CostOptionId = req.CostOptionId,
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Inheritance owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Inheritance account owner is retired");

            if (outcome.Result is null || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.InheritanceOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110InheritanceRejected", outcome.Reason);
            }

            var oldRows = LocalItemRules.All(before).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var newRows = LocalItemRules.All(assets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var changes = newRows.Values
                .Where(row => !oldRows.TryGetValue(row.Slot, out var old) || !LocalItemRules.Same(old, row))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            var cleared = oldRows.Keys.Except(newRows.Keys).ToArray();

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, 14, Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(ClampGoldU32(assets.Gold), changes, cleared))
            };

            if ((req.SourceList == 3 || req.TargetList == 3) && outcome.Account.Selected is { } character)
            {
                if (req.SourceList == 3)
                {
                    var wornSrc = assets.Worn.SingleOrDefault(r => r.Slot == req.SourceSlot);
                    bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                        req.SourceSlot, wornSrc is null ? null : LocalAssetsModule.ItemView(wornSrc))));
                }
                if (req.TargetList == 3)
                {
                    var wornDst = assets.Worn.SingleOrDefault(r => r.Slot == req.TargetSlot);
                    bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                        req.TargetSlot, wornDst is null ? null : LocalAssetsModule.ItemView(wornDst))));
                }
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 2, LocalActorProjection.Mode1(context, actor, true, assets)));
                foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                    bodies.Add((0, wornOpcode, wornBody));
                if ((req.SourceList == 3 && req.SourceSlot == 12) || (req.TargetList == 3 && req.TargetSlot == 12))
                    bodies.Add((0, 2, LocalActorProjection.Mode0(context, actor)));
                uint updatedFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, assets);
                bodies.Add((0, Client110EntryPackets.FameUpdateNoticeOpcode, Client110EntryPackets.FameUpdate(character.Id, updatedFame)));
            }

            bodies.Add((1, Client110FestivalItemsPackets.InheritanceOpcode,
                Client110FestivalItemsPackets.InheritanceAccepted15(
                    req.SourceSlot, req.SourceTemplateId, req.SourceList,
                    req.TargetSlot, req.TargetTemplateId, req.TargetList)));

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, before, assets, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 7), token, unlockSpecialChannelQuests);
            return new("Client110InheritanceCompleted");
        }
    }

    // ======================== C1734 智慧的产物装备改造 (9B -> 37B/38+10nB ACK1734 jmp ACK80) ========================

    private sealed class Remodel1734Handler(Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEquipmentRemodelRequest req;
            try
            {
                req = LocalEquipmentCraftPackets.ReadRemodel(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.RemodelOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110RemodelRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, req.Space, req.Slot, materialSlot: req.MaterialSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.RemodelOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110RemodelRejected", "Remodel resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.Remodel, req.Space, req.Slot, req.ItemId, req.MaterialSlot);
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Remodel owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Remodel account owner is retired");

            if (outcome.Result is not { } craftResult || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.RemodelOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110RemodelRejected", outcome.Reason);
            }

            LocalEquipmentUpgradeReward[] destroyRewards = [];
            if (craftResult.ResultCode == 3
                && assets.Receipts.TryGetValue($"equipment-craft:{assets.CharacterId}:{assets.Revision}", out var receipt))
            {
                destroyRewards = receipt.Grants
                    .Select(grant => new LocalEquipmentUpgradeReward(checked((short)grant.Slot), grant.TemplateId, grant.Granted))
                    .ToArray();
            }

            var view = new LocalEquipmentUpgradeView(
                0, command.List, command.Slot, craftResult.MaterialSlot, craftResult.MaterialRemaining,
                -1, 0, craftResult.PreviousLevel, craftResult.ResultCode, craftResult.NewLevel)
            {
                ProtectionSlot = -1,
                ProtectionRemaining = 0,
                Rewards = destroyRewards
            };

            byte[] ack37 = Client110FestivalItemsPackets.UpgradeAccepted37(view);
            await SendCraftAckAndDelta188Async(context, Client110FestivalItemsPackets.RemodelOpcode, packet.Sequence, command, outcome, ack37, token);
            return new("Client110RemodelCrafted");
        }
    }

    // ======================== C1847 希洛克 / C1902 奥兹玛史诗装备转换 ========================

    private sealed class RaidConvert110Handler(ushort opcode, Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            ImmutableArray<ushort> materialSlots;
            try
            {
                if (opcode == Client110FestivalItemsPackets.OzmaConvertOpcode)
                {
                    var ozma = LocalOzmaPatternConverterPackets.Read(packet.Body);
                    materialSlots = ozma.MaterialSlots;
                    command = new LocalEquipmentCraftCommand(
                        packet.Sequence, LocalEquipmentCraftMethod.RaidItemConvert, 0, ozma.DeviceSlot, 490021213, Selection: 3)
                    {
                        ConverterSlots = ozma.MaterialSlots,
                        NativeRequestPosition = context.NativeRequestPosition,
                        NativeRequestIsNew = context.NativeRequestIsNew
                    };
                }
                else
                {
                    var siroco = LocalSirocoConverterPackets.Read(packet.Body);
                    materialSlots = siroco.MaterialSlots;
                    command = new LocalEquipmentCraftCommand(
                        packet.Sequence, LocalEquipmentCraftMethod.RaidItemConvert, 0, siroco.DeviceSlot, 490021300, Selection: siroco.Set)
                    {
                        ConverterSlots = siroco.MaterialSlots,
                        NativeRequestPosition = context.NativeRequestPosition,
                        NativeRequestIsNew = context.NativeRequestIsNew
                    };
                }
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(0), token);
                return new("Client110RaidItemConvertRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, 0, command.Slot);
                if (context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snap)
                {
                    var bagRows = LocalItemRules.All(snap);
                    foreach (ushort mSlot in materialSlots)
                        if (bagRows.FirstOrDefault(r => r.Location == 0 && r.Slot == mSlot) is { } mItem)
                            ids.Add(mItem.Template.TemplateId);
                }
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(0), token);
                    return new("Client110RaidItemConvertRejected", "Raid converter resource preparation failed");
                }
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Raid converter owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Raid converter account owner is retired");

            if (outcome.Result is not { } result || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 0), token);
                return new("Client110RaidItemConvertRejected", outcome.Reason);
            }

            ushort resultSlot = checked((ushort)result.MaterialSlot);
            byte[] ackBody = outcome.Replayed
                ? Client110FestivalItemsPackets.Rejected3B(0)
                : opcode == Client110FestivalItemsPackets.OzmaConvertOpcode
                    ? LocalOzmaPatternConverterPackets.Success(resultSlot, result.MaterialId)
                    : LocalSirocoConverterPackets.Success(resultSlot, result.MaterialId, checked((ushort)command.Selection));

            // 客户端 ACK1847(0x3f5ab20)/ACK1902(0x3f5ad30) 会当场按 ResultSlot 从 g_Inven 取新装备对象，必须先发 188B N13 再发 ACK。
            await SendOrdinaryBag188Async(context, packet.Sequence, assets, token);
            await SendAckAsync(context, opcode, packet.Sequence, ackBody, token);
            return new("Client110RaidItemConverted");
        }
    }

    // ======================== C1931 神话装备转换 (100级为 C1908) ========================

    private sealed class MythologyTransform1931Handler(Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalMythologyTransformDto req;
            try
            {
                req = LocalMythologyTransformPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.MythologyTransformOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110MythologyTransformRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                var ids = CollectOwnedCraftIds(context, req.List, req.Slot, sourceList: 0, sourceSlot: req.SourceSlot);
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.MythologyTransformOpcode, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110MythologyTransformRejected", "Mythology transform resource preparation failed");
                }
            }

            var command = new LocalEquipmentCraftCommand(
                packet.Sequence, LocalEquipmentCraftMethod.MythologyTransform, req.List, req.Slot, req.TemplateId, SourceSlot: req.SourceSlot)
            {
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Mythology transform owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Mythology transform account owner is retired");

            if (outcome.Result is null || outcome.Assets is not { } assets)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.MythologyTransformOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 19), token);
                return new("Client110MythologyTransformRejected", outcome.Reason);
            }

            byte[] ackBody = outcome.Replayed
                ? Client110FestivalItemsPackets.Rejected3B(0)
                : LocalMythologyTransformPackets.Succeeded(command.Slot);

            // 客户端 ACK1931(0x3fa0c30 -> 0x11882b0) 按 ResultSlot 从 list=0 取新神话实例播放动画，必须先发 188B N13 再发 ACK。
            await SendOrdinaryBag188Async(context, packet.Sequence, assets, token);
            await SendAckAsync(context, Client110FestivalItemsPackets.MythologyTransformOpcode, packet.Sequence, ackBody, token);
            return new("Client110MythologyTransformCompleted");
        }
    }

    // ======================== C1854 / C1855 / C1946 / C1947 黑鸦之境装备圣者遴选 ========================

    private sealed class BlackSelection110Handler(ushort opcode, Action<IEnumerable<uint>>? prepareCraft = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try
            {
                command = opcode switch
                {
                    Client110FestivalItemsPackets.BlackSelectionRandomOpcode => BuildRandom(packet),
                    Client110FestivalItemsPackets.BlackSelectionApplyOpcode => BuildApply(packet, context),
                    Client110FestivalItemsPackets.BlackSelectionSelectOpcode => BuildSelect(packet),
                    _ => BuildTransfer(packet)
                };
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(0), token);
                return new("Client110EquipmentSelectionRejected", ex.Message);
            }

            if (prepareCraft is not null)
            {
                byte srcList = command.SelectionOperation == 3 ? command.SourceList : (byte)0;
                var ids = CollectOwnedCraftIds(context, command.List, command.Slot, sourceList: srcList, sourceSlot: command.SourceSlot);
                if (context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snap)
                    ids.AddRange(LocalItemRules.All(snap).Where(r => r.Location == 3).Select(r => r.Template.TemplateId));
                if (!TryPrepareCraftItems(context, prepareCraft, ids, token))
                {
                    await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(0), token);
                    return new("Client110EquipmentSelectionRejected", "Black Purgatory selection resource preparation failed");
                }
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalEquipmentCraftOutcome
                ?? throw new ProtocolException("Selection owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Selection account owner is retired");

            if (outcome.Result is not { SelectionResult: { } selection } || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await SendAckAsync(context, opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(outcome.ErrorCode ?? 0), token);
                return new("Client110EquipmentSelectionRejected", outcome.Reason);
            }

            var oldRows = LocalItemRules.All(before).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var newRows = LocalItemRules.All(assets).Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374).ToDictionary(r => r.Slot);
            var changes = newRows.Values
                .Where(row => !oldRows.TryGetValue(row.Slot, out var old) || !LocalItemRules.Same(old, row))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            var cleared = oldRows.Keys.Except(newRows.Keys).ToArray();

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, 14, Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(ClampGoldU32(assets.Gold), changes, cleared))
            };

            var changedWorn = assets.Worn
                .Where(row => before.Worn.SingleOrDefault(old => old.InstanceId == row.InstanceId) is not { } old || !LocalItemRules.Same(old, row))
                .ToArray();
            foreach (var row in changedWorn)
                bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(row.Slot, LocalAssetsModule.ItemView(row))));

            var state = selection.Candidate;
            byte[] abilities = state is null ? new byte[4] : [state.First, state.Second, state.Third, state.Fourth];
            byte[] ackBody = opcode switch
            {
                Client110FestivalItemsPackets.BlackSelectionRandomOpcode => LocalEquipmentSelectionPackets.RandomSucceeded(abilities, command.Mode),
                Client110FestivalItemsPackets.BlackSelectionApplyOpcode => LocalEquipmentSelectionPackets.ApplySucceeded(),
                _ => LocalEquipmentSelectionPackets.MutationSucceeded()
            };
            bodies.Add((1, opcode, ackBody));

            if (changedWorn.Length > 0 && outcome.Account.Selected is { } character)
            {
                var actor = LocalEntryModule.View(character);
                bodies.Add((0, 2, LocalActorProjection.Mode1(context, actor, true, assets)));
                foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                    bodies.Add((0, wornOpcode, wornBody));
                if (changedWorn.Any(r => r.Slot == 12))
                    bodies.Add((0, 2, LocalActorProjection.Mode0(context, actor)));
                uint updatedFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, assets);
                bodies.Add((0, Client110EntryPackets.FameUpdateNoticeOpcode, Client110EntryPackets.FameUpdate(character.Id, updatedFame)));
            }

            string? notice = selection.AnnounceMaximum ? "装备圣者遴选属性已适用，当前属性已达到最高档位。" : selection.Notice;
            if (!outcome.Replayed && notice is not null)
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(notice)));

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, before, assets, token);
            return new("Client110EquipmentSelectionCompleted");
        }

        private static LocalEquipmentCraftCommand BuildRandom(WirePacket packet)
        {
            var r = LocalEquipmentSelectionPackets.ReadRandom(packet.Body);
            return new(packet.Sequence, LocalEquipmentCraftMethod.Selection, r.List, r.Slot, r.TemplateId, Mode: checked((byte)r.Mode));
        }

        private static LocalEquipmentCraftCommand BuildApply(WirePacket packet, RouteContext context)
        {
            var r = LocalEquipmentSelectionPackets.ReadApply(packet.Body);
            byte list = 3;
            if (context.Session.Snapshot.Get<LocalEquipmentSelectionPending>() is { } pending
                && pending.Slot == r.Slot && pending.TemplateId == r.TemplateId)
                list = pending.List;
            return new(packet.Sequence, LocalEquipmentCraftMethod.Selection, list, r.Slot, r.TemplateId) { SelectionOperation = 1 };
        }

        private static LocalEquipmentCraftCommand BuildSelect(WirePacket packet)
        {
            var r = LocalEquipmentSelectionPackets.ReadSelect(packet.Body);
            return new(packet.Sequence, LocalEquipmentCraftMethod.Selection, r.List, r.Slot, 0,
                SourceSlot: r.MaterialSlot, Selection: r.AbilityId) { SelectionOperation = 2 };
        }

        private static LocalEquipmentCraftCommand BuildTransfer(WirePacket packet)
        {
            var r = LocalEquipmentSelectionPackets.ReadTransfer(packet.Body);
            return new(packet.Sequence, LocalEquipmentCraftMethod.Selection, r.SourceList, r.SourceSlot, 0,
                SourceList: r.TargetList, SourceSlot: r.TargetSlot) { SelectionOperation = 3 };
        }
    }

}
