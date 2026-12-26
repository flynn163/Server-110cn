using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 5 大核心养成系统 Host 路由与 188B 投影模块：
/// 1. 装备属性成长 / 成长券 / 完美成长券 / 属性等级转移 (C2012) & 属性传送 (C2013)
/// 2. 装备一键转移券 (C2082, 失败 11B)
/// 3. 扭曲的次元晶体词条洗练 (C2053 / C2054 / C507 Action 324,325,342,344 + N2429)
/// 4. 星辰百变装备兑换券与属性转换 (C1561, 成功 13B / 失败 15B) & 定制属性图鉴 (C2135 / C2136)
/// 5. 稀有克隆武器装扮变换器 (C1978, 成功 7B / 失败 3B)
/// </summary>
public static partial class Client110GrowthModule
{
    internal const string OptionGrowthSucceeded = "Client110OptionGrowthSucceeded";

    public static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false)
    {
        var handlers = new Dictionary<ushort, IFrameHandler>
        {
            [Client110GrowthPackets.OptionGrowthOpcode] = new OptionGrowth2012Handler(battlePass, quests, unlockSpecialChannelQuests),
            [Client110GrowthPackets.OptionTransmitOpcode] = new OptionTransmit2013Handler(battlePass),
            [Client110GrowthPackets.EquipChangeOpcode] = new EquipChange2082Handler(),
            [Client110GrowthPackets.OptionLotteryOpcode] = new OptionLottery2053Handler(),
            [Client110GrowthPackets.OptionLevelLotteryOpcode] = new OptionLevelLottery2054Handler(),
            [Client110GrowthPackets.MistGearExchangeOpcode] = new MistGearExchange1561Handler(quests, unlockSpecialChannelQuests),
            [Client110GrowthPackets.CollectionExtractOpcode] = new CollectionExtract2135Handler(quests, unlockSpecialChannelQuests),
            [Client110GrowthPackets.CollectionCollectOpcode] = new CollectionCollect2136Handler(quests, unlockSpecialChannelQuests),
            [Client110GrowthPackets.EquipmentSpecificitySaveOpcode] = new EquipmentSpecificitySave2137Handler(quests, unlockSpecialChannelQuests),
            [Client110GrowthPackets.BakalWeaponEffectOpcode] = LocalSessionProjectionGate.Serialize(new BakalWeaponEffectHandler()),
            [Client110GrowthPackets.WeaponCloneTransformOpcode] = new WeaponCloneTransform1978Handler(isSkin: false),
            [Client110GrowthPackets.SkinCloneTransformOpcode] = new WeaponCloneTransform1978Handler(isSkin: true)
        };
        RegisterEquipmentBookHandlers(handlers, quests, unlockSpecialChannelQuests);
        return handlers;
    }

    // 同模板转移、洗练后的槽位和模板号仍可相同，必须在提交新资产计划前核对原生请求。
    private static bool StaleGrowthRequest(RouteContext context, ushort sequence)
        => context.NativeRequestIsNew == false || context.NativeRequestPosition is { } position
            && (position < 0 || unchecked((ushort)position) != sequence);

    private static ReadOnlySpan<byte> CurrentGrowthBody(WirePacket packet, RouteContext context)
        => StaleGrowthRequest(context, packet.Sequence)
            ? throw new ProtocolException("Stale native growth request")
            : packet.Body;

    // ======================== C507 通道次元晶体 (324 / 325 / 342 / 344) ========================

    internal static async ValueTask<RouteResult> HandleCrystalAction507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        CancellationToken token)
    {
        if (dto.List != 0 || StaleGrowthRequest(context, sequence))
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110OptionCrystalRejected", dto.List != 0
                ? "Crystal must be in ordinary bag" : "Stale native crystal request");
        }

        LocalClient110OptionLotteryCommand command;
        switch (dto.Action)
        {
            case 324: // 0x144: DNF.exe 0x140df7170 实机打包为 arg0 = (targetSlot << 16) | targetList, arg1 = lockedOptionMask（扭曲晶体=0，清澈迷雾晶体1/2/3锁定=bit0..3）；兼容 0x140df6e5f 旧直传 arg0=targetSlot, arg1=targetList
            {
                byte targetList;
                ushort targetSlot;
                byte lockedOptionMask;
                if (dto.Argument0 > ushort.MaxValue)
                {
                    targetList = (byte)(dto.Argument0 & 0xFFFF);
                    targetSlot = (ushort)(dto.Argument0 >> 16);
                    lockedOptionMask = (byte)(dto.Argument1 & 0x0F);
                }
                else
                {
                    if (dto.Argument1 > byte.MaxValue)
                    {
                        await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                            LocalQuestTicketPackets.Rejected(dto), token);
                        return new("Client110OptionCrystalRejected", $"Crystal target list out of range: {dto.Argument1}");
                    }
                    targetList = (byte)dto.Argument1;
                    targetSlot = (ushort)dto.Argument0;
                    lockedOptionMask = 0;
                }
                command = new LocalClient110OptionLotteryCommand(
                    sequence,
                    TargetList: targetList,
                    TargetSlot: targetSlot,
                    TargetItemId: 0,
                    LockedOptionMask: lockedOptionMask,
                    CrystalSlot: dto.Slot);
                break;
            }
            case 325: // 0x145: 特殊/保底洗练晶体 (DNF.exe 0x140df73e7): arg0 = (targetSlot << 16) | targetList, arg1 = lockedMask
                command = new LocalClient110OptionLotteryCommand(
                    sequence,
                    TargetList: (byte)(dto.Argument0 & 0xFFFF),
                    TargetSlot: (ushort)(dto.Argument0 >> 16),
                    TargetItemId: 0,
                    LockedOptionMask: (byte)(dto.Argument1 & 0x0F),
                    CrystalSlot: dto.Slot);
                break;
            case 342: // 0x156: [new random option equipment lottery] 变异的次元晶体主界面 (DNF.exe 0x140df7366, mode==2): arg0 = (targetSlot << 16) | targetList, arg1 = 0
                if ((dto.Argument0 & 0xFFFF) > byte.MaxValue || dto.Argument1 != 0)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                        LocalQuestTicketPackets.Rejected(dto), token);
                    return new("Client110OptionCrystalRejected", $"Equipment lottery target out of range: arg0=0x{dto.Argument0:X}, arg1=0x{dto.Argument1:X}");
                }
                command = new LocalClient110OptionLotteryCommand(
                    sequence,
                    TargetList: (byte)(dto.Argument0 & 0xFFFF),
                    TargetSlot: (ushort)(dto.Argument0 >> 16),
                    TargetItemId: 0,
                    LockedOptionMask: 0,
                    CrystalSlot: dto.Slot,
                    IsEquipmentLottery: true);
                break;
            case 343: // 0x157: [new random option equipment lottery] (变异的次元晶体, DNF.exe 0x1452be3d0): arg0 = targetSlot, arg1 = targetList
                if (dto.Argument0 > ushort.MaxValue || dto.Argument1 > byte.MaxValue)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                        LocalQuestTicketPackets.Rejected(dto), token);
                    return new("Client110OptionCrystalRejected", $"Equipment lottery target out of range: slot={dto.Argument0}, list={dto.Argument1}");
                }
                command = new LocalClient110OptionLotteryCommand(
                    sequence,
                    TargetList: (byte)dto.Argument1,
                    TargetSlot: (ushort)dto.Argument0,
                    TargetItemId: 0,
                    LockedOptionMask: 0,
                    CrystalSlot: dto.Slot,
                    IsEquipmentLottery: true);
                break;
            case 344: // 0x158: arg0 = (listFlag << 16) | targetSlot, arg1 = (optSlot << 16) | newOptionId
                if ((dto.Argument0 >> 16) > byte.MaxValue || (dto.Argument1 >> 16) > 3 || (dto.Argument1 & 0xFFFF) == 0)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                        LocalQuestTicketPackets.Rejected(dto), token);
                    return new("Client110OptionCrystalRejected", "Invalid single option crystal selection");
                }
                command = new LocalClient110OptionLotteryCommand(
                    sequence,
                    TargetList: (byte)(dto.Argument0 >> 16),
                    TargetSlot: (ushort)(dto.Argument0 & 0xFFFF),
                    TargetItemId: 0,
                    LockedOptionMask: 0,
                    CrystalSlot: dto.Slot,
                    SingleChangeSlot: (byte)(dto.Argument1 >> 16),
                    SingleChangeOptionId: (ushort)(dto.Argument1 & 0xFFFF));
                break;
            default:
                await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                    LocalQuestTicketPackets.Rejected(dto), token);
                return new("Client110OptionCrystalRejected", $"Unsupported crystal C507 action {dto.Action}");
        }

        var effect = await context.Session.SubmitAsync(command, token);
        var outcome = effect.Outcome as LocalClient110GrowthOutcome
            ?? throw new ProtocolException("110CN crystal lottery owner omitted its result");
        if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
            throw new ProtocolException("110CN crystal lottery account owner is retired");

        if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110FestivalItemsPackets.ItemActionOpcode, sequence,
                LocalQuestTicketPackets.Rejected(dto), token);
            return new("Client110OptionCrystalRejected", outcome.Reason);
        }

        // DNF.exe 0x1445736b0 (ACK507) 会对 dto.Slot 执行本地数量 -1（剩 1 个时清槽），随后调用 0x140df5e50 刷新洗练窗口。
        // 因此必须：先推送目标装备更新（不含 dto.Slot）与 N2429，再发 ACK507，最后补发 dto.Slot 权威 N14 对齐，杜绝堆叠双扣。
        var bodies = BuildEquipmentGrowthProjection(
            context, outcome.Account.Selected, before, assets, command.TargetList, command.TargetSlot,
            deferredBagSlot: dto.Slot);
        if (!command.IsEquipmentLottery)
        {
            bodies.Add((0, Client110GrowthPackets.OptionLotteryCountNoticeOpcode,
                Client110GrowthPackets.OptionLotteryCountNotice4(outcome.Applied?.LotteryPityCount ?? 1)));
        }
        bodies.Add((1, Client110FestivalItemsPackets.ItemActionOpcode, LocalQuestTicketPackets.Accepted(dto)));
        bodies.Add((0, 14, Client110FestivalItemsModule.ConsumableSlotDelta188(assets, dto.Slot)));

        await Client110FestivalItemsModule.SendAllAsync(context, sequence, bodies, token);
        return new("Client110OptionCrystalUsed", $"action={dto.Action}; list={command.TargetList}; slot={command.TargetSlot}; lock=0x{command.LockedOptionMask:X}");
    }

    // ======================== C2012 装备属性成长 / 成长券 / 等级转移 ========================

    private sealed class OptionGrowth2012Handler(
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110OptionGrowthRequest req;
            try { req = Client110GrowthPackets.ReadOptionGrowth110(CurrentGrowthBody(packet, context)); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionGrowthOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110OptionGrowthRejected", ex.Message);
            }

            var beforeGameplay = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay;
            var effect = await context.Session.SubmitAsync(new LocalClient110OptionGrowthCommand(
                packet.Sequence, req.TargetList, req.TargetSlot, req.TargetItemId,
                req.MaterialSlot, req.MaterialItemId, req.GrowType, req.TicketSlot, req.IsPerfectOrTransfer), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Option growth owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Option growth account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionGrowthOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110OptionGrowthRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            AppendCollectionNoticeIfChanged(bodies, beforeGameplay, outcome.Account.Selected?.Gameplay);
            bodies.Add((1, Client110GrowthPackets.OptionGrowthOpcode,
                Client110GrowthPackets.OptionGrowthAccepted2(outcome.Applied?.ResultFlag ?? 0)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            if (before.Premium.BattlePass != assets.Premium.BattlePass
                && battlePass?.Invoke() is { } passDefinition)
            {
                await Client110MallGiftModule.ProjectBattlePass110Async(context, packet.Sequence, outcome.Account, passDefinition, token);
            }
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, LocalQuestsRules.IsClient110OptionUpgradeQuest, token, unlockSpecialChannelQuests);
            return new(OptionGrowthSucceeded);
        }
    }

    // ======================== C2013 装备属性传送 / 图鉴传送 ========================

    private sealed class OptionTransmit2013Handler(Func<LocalBattlePassDefinition?>? battlePass = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110OptionTransmitRequest req;
            try { req = Client110GrowthPackets.ReadOptionTransmit110(CurrentGrowthBody(packet, context)); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionTransmitOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110OptionTransmitRejected", ex.Message);
            }

            var beforeGameplay = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay;
            var effect = await context.Session.SubmitAsync(new LocalClient110OptionTransmitCommand(
                packet.Sequence, req.TargetList, req.TargetSlot, req.TargetItemId, req.TargetOptionSlot,
                req.MaterialSlot, req.MaterialItemId, req.MaterialOptionSlot, req.TicketSlot, req.DictionaryOptionId), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Option transmit owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Option transmit account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionTransmitOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110OptionTransmitRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            AppendCollectionNoticeIfChanged(bodies, beforeGameplay, outcome.Account.Selected?.Gameplay);
            bodies.Add((1, Client110GrowthPackets.OptionTransmitOpcode, Client110GrowthPackets.OptionTransmitAccepted1()));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            if (before.Premium.BattlePass != assets.Premium.BattlePass
                && battlePass?.Invoke() is { } passDefinition)
            {
                await Client110MallGiftModule.ProjectBattlePass110Async(context, packet.Sequence, outcome.Account, passDefinition, token);
            }
            return new("Client110OptionTransmitSucceeded");
        }
    }

    // ======================== C2082 装备一键转移券 (失败必须 11B!) ========================

    private sealed class EquipChange2082Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EquipChangeRequest req;
            try { req = Client110GrowthPackets.ReadEquipChange110(CurrentGrowthBody(packet, context)); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.EquipChangeOpcode, packet.Sequence,
                    Client110GrowthPackets.EquipChangeRejected11(19), token);
                return new("Client110EquipChangeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110EquipChangeCommand(
                packet.Sequence,
                req.NewEquipSlots.ToImmutableArray(),
                req.NewEquipItemIds.ToImmutableArray(),
                req.TicketList,
                req.TicketSlot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Equip change owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Equip change account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.Account.Selected is not { } character)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.EquipChangeOpcode, packet.Sequence,
                    Client110GrowthPackets.EquipChangeRejected11(outcome.ErrorCode), token);
                return new("Client110EquipChangeRejected", outcome.Reason);
            }

            var actor = LocalEntryModule.View(character);
            uint updatedFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, assets);
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)),
                (0, 2, LocalActorProjection.Mode0(context, actor)),
                (0, 2, LocalActorProjection.Mode1(context, actor, true, assets)),
            };
            foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                bodies.Add((0, wornOpcode, wornBody));
            bodies.Add((0, Client110EntryPackets.FameUpdateNoticeOpcode, Client110EntryPackets.FameUpdate(character.Id, updatedFame)));
            bodies.Add((0, Client110GrowthPackets.EquipmentSpecificityNoticeOpcode,
                Client110GrowthPackets.EquipmentSpecificityNotice(
                    LocalActorProjection.ResolveClient110EquipmentSpecificity(character, assets))));
            bodies.Add((1, Client110GrowthPackets.EquipChangeOpcode, Client110GrowthPackets.EquipChangeAccepted1()));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110EquipChangeSucceeded");
        }
    }

    // ======================== C2053 / C2054 扭曲的次元晶体洗词条 ========================

    private sealed class OptionLottery2053Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110OptionLotteryRequest req;
            try { req = Client110GrowthPackets.ReadOptionLottery110(CurrentGrowthBody(packet, context)); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionLotteryOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110OptionLotteryRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110OptionLotteryCommand(
                packet.Sequence, req.TargetList, req.TargetSlot, req.TargetItemId, req.LockedOptionMask), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Option lottery owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Option lottery account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                var failure = Client110GrowthPackets.Rejected3B(outcome.ErrorCode);
                if (outcome.Reason == LocalClient110GrowthRules.OptionChangeLimitReached)
                {
                    // ACK2053 的默认错误码没有客户端提示，旧界面或重复确认仍可能提交。
                    await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
                        [(1, Client110GrowthPackets.OptionLotteryOpcode, failure),
                         (0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(
                             "这件装备的属性变更次数已用完。未扣除金币和材料。"))], token);
                }
                else
                    await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionLotteryOpcode,
                        packet.Sequence, failure, token);
                return new("Client110OptionLotteryRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            // 材料变更次数保存在装备自身的 UsedCount，不改动次元晶体保底计数。
            if (outcome.Applied is { LotteryPityCount: > 0 } lottery)
                bodies.Add((0, Client110GrowthPackets.OptionLotteryCountNoticeOpcode,
                    Client110GrowthPackets.OptionLotteryCountNotice4(lottery.LotteryPityCount)));
            bodies.Add((1, Client110GrowthPackets.OptionLotteryOpcode, Client110GrowthPackets.OptionLotteryAccepted1()));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110OptionLotterySucceeded");
        }
    }

    private sealed class OptionLevelLottery2054Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110OptionLevelLotteryRequest req;
            try { req = Client110GrowthPackets.ReadOptionLevelLottery110(CurrentGrowthBody(packet, context)); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionLevelLotteryOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110OptionLevelLotteryRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110OptionLotteryCommand(
                packet.Sequence, req.TargetList, req.TargetSlot, req.TargetItemId, 0, IsLevelReroll: true), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Option level lottery owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Option level lottery account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded || outcome.Assets is not { } assets || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.OptionLevelLotteryOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110OptionLevelLotteryRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, req.TargetList, req.TargetSlot);
            bodies.Add((1, Client110GrowthPackets.OptionLevelLotteryOpcode, Client110GrowthPackets.OptionLotteryAccepted1()));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110OptionLevelLotterySucceeded");
        }
    }

    // ======================== C1561 星辰百变装备兑换券 (成功 13B / 失败 15B!) ========================

    private sealed class MistGearExchange1561Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110MistGearExchangeRequest req;
            try { req = Client110GrowthPackets.ReadMistGearExchange110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.MistGearExchangeOpcode, packet.Sequence,
                    Client110GrowthPackets.MistGearExchangeRejected15(19, 10), token);
                return new("Client110MistGearExchangeRejected", ex.Message);
            }

            bool stale = StaleGrowthRequest(context, packet.Sequence);
            if (stale || req.Option0 > ushort.MaxValue || req.Option1 > ushort.MaxValue
                || req.Option2 > ushort.MaxValue || req.Option3 > ushort.MaxValue)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.MistGearExchangeOpcode, packet.Sequence,
                    Client110GrowthPackets.MistGearExchangeRejected15(19, req.ExchangeType), token);
                return new("Client110MistGearExchangeRejected", stale
                    ? "Stale native MistGear request" : "MistGear option ID exceeds U16");
            }

            var beforeGameplay = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay;
            var effect = await context.Session.SubmitAsync(new LocalClient110MistGearExchangeCommand(
                packet.Sequence, req.SourceSlot, req.SourceItemId, req.SourceList, req.TargetItemId,
                req.ExchangeType, (ushort)req.Option0, (ushort)req.Option1, (ushort)req.Option2, (ushort)req.Option3,
                req.ExtraOptionFlag), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("MistGear exchange owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("MistGear exchange account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets
                || outcome.BeforeAssets is not { } before
                || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.MistGearExchangeOpcode, packet.Sequence,
                    Client110GrowthPackets.MistGearExchangeRejected15(outcome.ErrorCode, req.ExchangeType), token);
                return new("Client110MistGearExchangeRejected", outcome.Reason);
            }

            var bodies = BuildEquipmentGrowthProjection(
                context, outcome.Account.Selected, before, assets, req.SourceList, (ushort)Math.Min(req.SourceSlot, ushort.MaxValue));
            AppendCollectionNoticeIfChanged(bodies, beforeGameplay, outcome.Account.Selected?.Gameplay);
            bodies.Add((1, Client110GrowthPackets.MistGearExchangeOpcode,
                Client110GrowthPackets.MistGearExchangeAccepted13(applied.ExchangeType, applied.ResultItemId, applied.ResultSlot)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 16), token, unlockSpecialChannelQuests);
            return new("Client110MistGearExchangeSucceeded");
        }
    }

    // ======================== C2135 / C2136 定制属性图鉴提取与兑换 ========================

    private sealed class CollectionExtract2135Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110CollectionExtractRequest req;
            try { req = Client110GrowthPackets.ReadCollectionExtract110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.CollectionExtractOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110CollectionExtractRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalClient110CollectionExtractCommand(packet.Sequence, req.ItemId, req.Slot), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Collection extract owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Collection extract account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets
                || outcome.BeforeAssets is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.CollectionExtractOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110CollectionExtractRejected", outcome.Reason);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            foreach (var deltaBody in Client110DungeonModule.BuildBagDeltaN14(before, assets, refreshWallets: false))
                bodies.Add((0, 14, deltaBody));
            bodies.Add((0, Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,
                Client110GrowthPackets.CustomOptionCollectionNotice(
                    LocalCustomOptionCollectionRules.ToNoticeGroups(outcome.Account.Selected?.Gameplay))));
            bodies.Add((1, Client110GrowthPackets.CollectionExtractOpcode,
                Client110GrowthPackets.CollectionExtractAccepted1()));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110CollectionExtractSucceeded", JsonSerializer.Serialize(new { req.ItemId, req.Slot, outcome.Applied?.ResultItemId, outcome.Applied?.ResultSlot }));
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 5), token, unlockSpecialChannelQuests);
            return new("Client110CollectionExtractSucceeded");
        }
    }

    private sealed class CollectionCollect2136Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110CollectionCollectRequest req;
            try { req = Client110GrowthPackets.ReadCollectionCollect110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.CollectionCollectOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110CollectionCollectRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalClient110CollectionExchangeCommand(packet.Sequence, req.GroupId, req.OptionId, req.ExchangeCount), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Collection exchange owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Collection exchange account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets
                || outcome.BeforeAssets is not { } before
                || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.CollectionCollectOpcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110CollectionCollectRejected", outcome.Reason);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            foreach (var deltaBody in Client110DungeonModule.BuildBagDeltaN14(before, assets, refreshWallets: false))
                bodies.Add((0, 14, deltaBody));
            bodies.Add((0, Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,
                Client110GrowthPackets.CustomOptionCollectionNotice(
                    LocalCustomOptionCollectionRules.ToNoticeGroups(outcome.Account.Selected?.Gameplay))));
            bodies.Add((1, Client110GrowthPackets.CollectionCollectOpcode,
                Client110GrowthPackets.CollectionCollectAccepted9(applied.ResultItemId, applied.RewardCount)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110CollectionCollectSucceeded", JsonSerializer.Serialize(new { req.GroupId, req.OptionId, req.ExchangeCount, applied.ResultItemId, applied.RewardCount }));
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 5), token, unlockSpecialChannelQuests);
            return new("Client110CollectionCollectSucceeded");
        }
    }

    private static void AppendCollectionNoticeIfChanged(
        List<(byte Class, ushort Opcode, byte[] Body)> bodies,
        LocalGameplayProfile? beforeGameplay,
        LocalGameplayProfile? afterGameplay)
    {
        if (LocalCustomOptionCollectionRules.HasChanged(beforeGameplay, afterGameplay))
        {
            bodies.Add((0, Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,
                Client110GrowthPackets.CustomOptionCollectionNotice(
                    LocalCustomOptionCollectionRules.ToNoticeGroups(afterGameplay))));
        }
    }

    // ======================== C1978 稀有克隆武器装扮变换器 / C2158 稀有克隆皮肤装扮变换器 (7B ACK) ========================

    private sealed class WeaponCloneTransform1978Handler(bool isSkin = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort opcode = isSkin ? Client110GrowthPackets.SkinCloneTransformOpcode : Client110GrowthPackets.WeaponCloneTransformOpcode;
            string prefix = isSkin ? "Client110SkinCloneTransform" : "Client110WeaponCloneTransform";
            Client110WeaponCloneTransformRequest req;
            try { req = Client110GrowthPackets.ReadWeaponCloneTransform110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, opcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(19), token);
                return new(prefix + "Rejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalClient110WeaponCloneTransformCommand(
                packet.Sequence,
                req.TransformMode,
                req.TicketSlot,
                req.TicketItemId,
                req.SelectedAbilityIndex,
                req.SelectedTargetTemplateId,
                req.AvatarSlot,
                req.SourceAvatarTemplateId,
                IsSkin: isSkin), token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Clone transform owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Clone transform account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets
                || outcome.Account.Selected is not { } character
                || outcome.Applied is not { } applied)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, opcode, packet.Sequence,
                    Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new(prefix + "Rejected", outcome.Reason);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, 13, Client110FestivalItemsModule.AvatarBagPacket188(character)),
                (0, 14, Client110FestivalItemsModule.ConsumableSlotDelta188(assets, req.TicketSlot)),
                (1, opcode,
                    Client110GrowthPackets.WeaponCloneTransformAccepted7(applied.NewAbilityIndex, applied.ResultItemId))
            };

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new(prefix + "Succeeded");
        }
    }

    // ======================== 公共 188B 背包/穿戴差分投影辅助 ========================

    private static List<(byte Class, ushort Opcode, byte[] Body)> BuildEquipmentGrowthProjection(
        RouteContext context,
        LocalCharacter? character,
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot assets,
        byte targetList,
        ushort targetSlot,
        ushort? deferredBagSlot = null)
    {
        var oldRows = LocalItemRules.All(before)
            .Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374)
            .ToDictionary(r => r.Slot);
        var newRows = LocalItemRules.All(assets)
            .Where(r => r.Location == 0 && r.Slot is >= 3 and <= 374)
            .ToDictionary(r => r.Slot);
        var changes = newRows.Values
            .Where(r => deferredBagSlot is not ushort skip || r.Slot != skip)
            .Select(LocalAssetsModule.ItemView)
            .Where(row => !oldRows.TryGetValue(row.Slot, out var old)
                || !Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(old)).AsSpan().SequenceEqual(Client110AssetsPackets.ItemRow(row)))
            .ToArray();
        var cleared = oldRows.Keys
            .Except(newRows.Keys)
            .Where(slot => deferredBagSlot is not ushort skip || slot != skip)
            .ToArray();
        var templateChangedSlots = newRows.Values
            .Where(row => (deferredBagSlot is not ushort skip || row.Slot != skip)
                && oldRows.TryGetValue(row.Slot, out var old)
                && old.Template.TemplateId != row.Template.TemplateId)
            .Select(row => row.Slot)
            .ToArray();

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
        if (templateChangedSlots.Length > 0)
        {
            bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(
                Client110FestivalItemsModule.ClampGoldU32(assets.Gold), [], templateChangedSlots)));
        }
        if (changes.Length > 0 || cleared.Length > 0 || before.Gold != assets.Gold || deferredBagSlot is null)
        {
            bodies.Add((0, 14, Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(
                Client110FestivalItemsModule.ClampGoldU32(assets.Gold), changes, cleared)));
        }

        if (Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before, assets) is { } accountCargoBody)
            bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, accountCargoBody));
        if (Client110AssetsSkillsModule.BuildCargoChangePacket110(before, assets, 2) is { } personalCargoBody)
            bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, personalCargoBody));
        if (Client110AssetsSkillsModule.BuildCargoChangePacket110(before, assets, LocalItemRules.ExtendedPersonalCargoLocation) is { } extCargoBody)
            bodies.Add((0, Client110EntryPackets.CargoNoticeOpcode, extCargoBody));

        if (targetList == 3 && character is not null)
        {
            bodies.Add((0, 2, LocalActorProjection.Mode1(context, LocalEntryModule.View(character), true, assets)));
            foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                bodies.Add((0, wornOpcode, wornBody));
            uint updatedFame = LocalActorProjection.ResolveClient110Fame(
                context.Session.Snapshot.Get<LocalAccountSnapshot>(), character, assets);
            bodies.Add((0, Client110EntryPackets.FameUpdateNoticeOpcode, Client110EntryPackets.FameUpdate(character.Id, updatedFame)));
            bodies.Add((0, Client110GrowthPackets.EquipmentSpecificityNoticeOpcode,
                Client110GrowthPackets.EquipmentSpecificityNotice(
                    LocalActorProjection.ResolveClient110EquipmentSpecificity(character, assets))));
        }

        return bodies;
    }

    // ======================== C2137 / N2432 神界装备特性 / 天赋书 ========================

    private sealed class EquipmentSpecificitySave2137Handler(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EquipmentSpecificitySaveRequest req;
            try { req = Client110GrowthPackets.ReadEquipmentSpecificitySave110(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.EquipmentSpecificitySaveOpcode,
                    packet.Sequence, Client110GrowthPackets.Rejected3B(19), token);
                return new("Client110EquipmentSpecificityRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalClient110EquipmentSpecificitySaveCommand(
                    packet.Sequence,
                    req.Category,
                    req.SelectedCount,
                    req.Slot0,
                    req.Slot1,
                    req.Slot2,
                    req.Slot3,
                    req.Slot4,
                    req.Slot5),
                token);
            var outcome = effect.Outcome as LocalClient110GrowthOutcome
                ?? throw new ProtocolException("Equipment specificity owner omitted its result");
            if (outcome.StatusKind == LocalClient110GrowthStatus.LeaseLost)
                throw new ProtocolException("Equipment specificity account owner is retired");

            if (outcome.StatusKind != LocalClient110GrowthStatus.Succeeded
                || outcome.Assets is not { } assets
                || outcome.Account.Selected is not { } character)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, Client110GrowthPackets.EquipmentSpecificitySaveOpcode,
                    packet.Sequence, Client110GrowthPackets.Rejected3B(outcome.ErrorCode), token);
                return new("Client110EquipmentSpecificityRejected", outcome.Reason);
            }

            var specView = LocalActorProjection.ResolveClient110EquipmentSpecificity(character, assets);
            uint updatedFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, assets);
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, Client110GrowthPackets.EquipmentSpecificityNoticeOpcode, Client110GrowthPackets.EquipmentSpecificityNotice(specView)),
                (0, Client110EntryPackets.FameUpdateNoticeOpcode, Client110EntryPackets.FameUpdate(character.Id, updatedFame)),
                (1, Client110GrowthPackets.EquipmentSpecificitySaveOpcode, Client110GrowthPackets.EquipmentSpecificitySaveAccepted1())
            };
            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context, packet.Sequence, quests, static q => LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 15), token, unlockSpecialChannelQuests);
            return new("Client110EquipmentSpecificitySucceeded");
        }
    }
}
