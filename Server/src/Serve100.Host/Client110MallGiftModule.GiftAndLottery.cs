using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110MallGiftModule
{
    private sealed class GiftBoxHandler(
        ILocalFateCatalog? fate,
        ILocalFateRewardBoxCatalog? fateRewards,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (IsFateBoxRequest(packet, context, fate, fateRewards))
                return await HandleFateBoxAsync(packet, context, token);

            LocalGiftBoxUseRequest selected;
            try
            {
                selected = Client110MallGiftPackets.ReadGiftBoxUse110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence,
                    Client110CommercePackets.BoxOpenRejected(0), token);
                await context.RecordResultAsync("Client110GiftBoxRejected", ex.Message);
                return new("Client110GiftBoxRejected", ex.Message);
            }

            var command = new LocalCashPackageOpenCommand(packet.Sequence, selected.Slot)
            {
                RequestOpcode = Client110MallGiftPackets.GiftBoxUseOpcode,
                Category = selected.Category,
                Subcategory = selected.Subcategory,
                RandomRequest = selected.Random,
                OpenCount = selected.OpenCount,
                Body = ImmutableArray.Create(packet.Body.ToArray()),
                Candidates = selected.Candidates.Select(c => new LocalGiftBoxRequestChoices(
                    c.Items.Select(id => new LocalGiftBoxSelection(id, 0)).ToImmutableArray(),
                    c.Attributes.Select(a => new LocalGiftBoxAttributeSelection(a.TemplateId, a.Ability)).ToImmutableArray())
                {
                    Runes = c.Runes.Select(r => new Serve100.Game.LocalGiftBoxRuneSelection(r.TemplateId, r.First, r.Second, r.Third)).ToImmutableArray()
                }).ToImmutableArray()
            };

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Gift box owner omitted its result");

            await context.RecordResultAsync("Client110GiftBox" + outcome.Result, JsonSerializer.Serialize(new
            {
                selected.Slot,
                selected.OpenCount,
                outcome.OpenedBoxTemplate,
                outcome.Reason,
                outcome.GiftFailure
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Gift box account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                ushort error = outcome.Result == LocalCommerceStatus.Rejected
                    && outcome.GiftFailure == LocalGiftFailure.Inventory
                    && packet.Body.Length != 91
                    ? (ushort)4
                    : (ushort)0;
                string notice = outcome.Result == LocalCommerceStatus.PersistenceFailure
                    ? "礼盒开启结果保存失败，请稍后重试。"
                    : LocalCommerceModule.GiftFailureMessage(outcome.GiftFailure);
                await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence,
                    Client110CommercePackets.BoxOpenRejected(error), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(notice), token);
                await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
                return new("Client110GiftBox" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Gift box result omitted its committed assets");
            byte[] ackBody;
            if (outcome.CargoStageGiftApplied)
            {
                uint boxId = outcome.OpenedBoxTemplate != 0 ? outcome.OpenedBoxTemplate : 490709682u;
                ackBody = Client110CommercePackets.BoxOpenAccepted(boxId, selected.Slot, [],
                    openedCount: selected.OpenCount, displayMode: 0);
            }
            else
            {
                var rewards = BuildBoxRewards(outcome, assets);
                ackBody = Client110CommercePackets.BoxOpenAccepted(outcome.OpenedBoxTemplate, selected.Slot, rewards,
                    openedCount: selected.OpenCount, displayMode: 0);
            }

            await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence, ackBody, token);
            await ProjectGiftContainers188Async(context, packet.Sequence, outcome, assets, clock(), token, beforeAssets);
            await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
            return new("Client110GiftBox" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleFateBoxAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalFateBoxRequest request;
            try
            {
                request = LocalFateBoxPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence,
                    Client110CommercePackets.BoxOpenRejected(0), token);
                await context.RecordResultAsync("Client110FateBoxRejected", ex.Message);
                return new("Client110FateBoxRejected", ex.Message);
            }

            var gate = LocalSessionProjectionGate.For(context.Session);
            await gate.WaitAsync(token);
            try
            {
                var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var effect = await context.Session.SubmitAsync(
                    new LocalFateBoxCommand(packet.Sequence, request.Slot, request.Count, request.CompleteBody), token);
                if (effect.Outcome is not LocalFateBoxOutcome outcome)
                    throw new ProtocolException("Activity box outcome is unavailable");
                if (outcome.Result == LocalFateBoxStatus.LeaseLost)
                    throw new ProtocolException("Activity box owner is retired");

                if (outcome.Result is LocalFateBoxStatus.Opened or LocalFateBoxStatus.Replayed)
                {
                    var assets = outcome.Assets ?? throw new ProtocolException("Activity box omitted committed assets");
                    byte[] ackBody = Client110CommercePackets.BoxOpenAccepted(
                        outcome.SourceTemplate,
                        outcome.SourceSlot,
                        [new Client110BoxReward(outcome.RewardTemplate, outcome.RewardCount, outcome.RewardAttachType, 0)],
                        openedCount: outcome.Consumed,
                        displayMode: 0);

                    await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence, ackBody, token);
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, assets, token);
                    if (outcome.RewardCommonInventory)
                    {
                        var common = BuildBagViews(assets, LocalItemRules.CommonInventoryLocation);
                        await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence,
                            Client110MallGiftPackets.PublicCargo188(common), token);
                    }
                }
                else
                {
                    await SendAckAsync(context, Client110MallGiftPackets.GiftBoxUseOpcode, packet.Sequence,
                        Client110CommercePackets.BoxOpenRejected(0), token);
                }

                return new("Client110FateBox" + outcome.Status, outcome.Reason);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private sealed class CashPackageHandler(Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalGiftBoxRequest box;
            try
            {
                box = LocalCommercePackets.ReadGiftBoxOpen(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.CashPackageOpenOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(0), token);
                await context.RecordResultAsync("Client110CashPackageRejected", ex.Message);
                return new("Client110CashPackageRejected", ex.Message);
            }

            var command = new LocalCashPackageOpenCommand(packet.Sequence, box.Slot)
            {
                Selections = box.Selections.Select(s => new LocalGiftBoxSelection(s.TemplateId, s.Option)).ToImmutableArray(),
                Body = ImmutableArray.Create(packet.Body.ToArray())
            };

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Cash package owner omitted its result");

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Cash package account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                ushort error = outcome.Error != 0
                    ? outcome.Error
                    : outcome.Result == LocalCommerceStatus.Rejected && outcome.GiftFailure == LocalGiftFailure.Inventory
                        ? (ushort)4
                        : (ushort)0;
                string notice = outcome.Result == LocalCommerceStatus.PersistenceFailure
                    ? "礼盒开启结果保存失败，请稍后重试。"
                    : LocalCommerceModule.GiftFailureMessage(outcome.GiftFailure);
                await SendAckAsync(context, Client110MallGiftPackets.CashPackageOpenOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(error), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(notice), token);
                await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
                return new("Client110CashPackage" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Cash package omitted its committed assets");
            await SendAckAsync(context, Client110MallGiftPackets.CashPackageOpenOpcode, packet.Sequence,
                LocalCommercePackets.CashPackageOpened(box.Slot), token);
            await ProjectGiftContainers188Async(context, packet.Sequence, outcome, assets, clock(), token, beforeAssets);
            await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
            return new("Client110CashPackage" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class LotteryHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalLotteryRequest request;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.LotteryOpcode, packet.Body, 4);
                request = LocalLotteryPackets.Read(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.LotteryOpcode, packet.Sequence,
                    Client110MallGiftPackets.LotteryRejected(0), token);
                await context.RecordResultAsync("Client110LotteryRejected", ex.Message);
                return new("Client110LotteryRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(
                new LocalLotteryOpenCommand(packet.Sequence, request.SourceSlot, request.DoubleReward), token);

            // Rune / talisman random box branch returned as LocalCommerceOutcome.
            if (result.Outcome is LocalCommerceOutcome runeOutcome)
            {
                if (runeOutcome.Result == LocalCommerceStatus.LeaseLost)
                    throw new ProtocolException("Rune gift account owner is retired");

                byte[] runeReply;
                if (runeOutcome.Result == LocalCommerceStatus.PackageOpened)
                {
                    if (runeOutcome.GiftSpecialGrants.Length != 1
                        || runeOutcome.GiftSpecialGrants[0] is not
                        {
                            Template.Kind: LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone,
                            Location: 46
                        } reward)
                    {
                        throw new ProtocolException("110CN rune gift commit requires one committed talisman/rune reward");
                    }
                    runeReply = Client110MallGiftPackets.LotteryAccepted188(request.SourceSlot, LocalSpecialAssetsModule.ItemView(reward));
                }
                else
                {
                    runeReply = Client110MallGiftPackets.LotteryRejected(0);
                }

                await SendAckAsync(context, Client110MallGiftPackets.LotteryOpcode, packet.Sequence, runeReply, token);
                if (runeOutcome.Assets is { } runeAssets && runeOutcome.Account.Selected is { } character)
                {
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, runeAssets, token);
                    var special = character.Gameplay.SpecialAssets;
                    var runeBag = special.Items
                        .Where(r => r.Location == 46 && r.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
                        .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                    var runeWorn = special.Items
                        .Where(r => r.Location == 3 && r.Template.Kind == LocalSpecialItemKind.RuneTotem)
                        .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                    await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence,
                        Client110MallGiftPackets.RuneBag188(runeBag), token);
                    await SendNoticeAsync(context, 14, packet.Sequence,
                        Client110MallGiftPackets.RuneWorn188(runeWorn), token);
                }

                await context.RecordResultAsync("Client110RuneGift" + runeOutcome.Result, runeOutcome.Reason);
                return new("Client110RuneGift" + runeOutcome.Result, runeOutcome.Reason);
            }

            var outcome = result.Outcome as LocalLotteryOutcome
                ?? throw new ProtocolException("Lottery owner omitted its outcome");
            if (outcome.Result == LocalLotteryStatus.LeaseLost)
                throw new ProtocolException("Lottery account owner is retired");

            byte[] reply;
            if (outcome.Result == LocalLotteryStatus.Opened)
            {
                var reward = outcome.Reward ?? throw new ProtocolException("Lottery commit omitted its actual reward");
                if (!LocalLotteryRules.SupportsReward(reward.Template) || reward.Location != 0)
                    throw new ProtocolException("110CN lottery reply requires an ordinary bag reward");
                bool isStackable = reward.Template.Kind == LocalItemKind.Stackable;
                bool validDestSlot = isStackable
                    ? reward.Slot is (>= 3 and <= 8) or (>= 65 and <= 374)
                    : reward.Slot is >= 3 and <= 64;
                if (!validDestSlot)
                    throw new ProtocolException("110CN lottery reward destination slot is invalid");
                reply = Client110MallGiftPackets.LotteryAccepted188(
                    request.SourceSlot,
                    Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(reward)));
            }
            else
            {
                reply = Client110MallGiftPackets.LotteryRejected(0);
            }

            await SendAckAsync(context, Client110MallGiftPackets.LotteryOpcode, packet.Sequence, reply, token);
            if (outcome.Assets is { } assets)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, assets, token);

            await context.RecordResultAsync("Client110Lottery" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.SourceSlot,
                request.DoubleReward,
                outcome.Reason
            }));
            return new("Client110Lottery" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class RandomBoxExpandHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalRandomBoxRequest request;
            try
            {
                request = Client110MallGiftPackets.ReadRandomBoxExpand1122(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.RandomBoxExpandOpcode, packet.Sequence,
                    LocalRandomBoxPackets.Rejected(), token);
                await context.RecordResultAsync("Client110RandomBoxRejected", ex.Message);
                return new("Client110RandomBoxRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(
                new LocalRandomBoxOpenCommand(packet.Sequence, request.SourceSlot, request.SourceTemplateId,
                    request.KeySlot, request.KeyTemplateId, request.Count), token);
            var outcome = effect.Outcome as LocalRandomBoxOutcome
                ?? throw new ProtocolException("Random-box owner omitted its outcome");
            if (outcome.Result == LocalRandomBoxStatus.LeaseLost)
                throw new ProtocolException("Random-box account owner is retired");

            byte[] reply = outcome.Result == LocalRandomBoxStatus.Opened
                ? Client110MallGiftPackets.RandomBoxAccepted188(
                    request.SourceSlot,
                    request.KeySlot,
                    request.Count,
                    outcome.Rewards.Select(row =>
                        LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(row) with { CountOrQuality = row.Count })).ToArray())
                : LocalRandomBoxPackets.Rejected();

            await SendAckAsync(context, Client110MallGiftPackets.RandomBoxExpandOpcode, packet.Sequence, reply, token);
            if (outcome.Assets is { } assets)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, assets, token);

            await context.RecordResultAsync("Client110RandomBox" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.SourceSlot,
                request.SourceTemplateId,
                request.KeySlot,
                request.KeyTemplateId,
                request.Count,
                outcome.Reason
            }));
            return new("Client110RandomBox" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class RandomBoxSingleHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110RandomBoxSingleRequest request;
            try
            {
                request = Client110MallGiftPackets.ReadRandomBoxSingle208(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.RandomBoxSingleOpcode, packet.Sequence,
                    LocalRandomBoxPackets.Rejected(), token);
                await context.RecordResultAsync("Client110RandomBoxSingleRejected", ex.Message);
                return new("Client110RandomBoxSingleRejected", ex.Message);
            }

            var snapshotAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            uint boxTemplateId = 0;
            uint keyTemplateId = 0;
            if (snapshotAssets is not null)
            {
                var items = LocalItemRules.All(snapshotAssets);
                boxTemplateId = items.SingleOrDefault(r => r.Location == 0 && r.Slot == request.BoxSlot)?.Template.TemplateId ?? 0;
                keyTemplateId = items.SingleOrDefault(r => r.Location == 0 && r.Slot == request.KeySlot)?.Template.TemplateId ?? 0;
            }

            if (boxTemplateId == LocalSewingMachineConstants.SewingMachineTemplateId)
            {
                var sewEffect = await context.Session.SubmitAsync(
                    new LocalSewingMachineOpenCommand(packet.Sequence, request.BoxSlot, boxTemplateId, request.KeySlot, keyTemplateId), token);
                var sewOutcome = sewEffect.Outcome as LocalSewingMachineOutcome
                    ?? throw new ProtocolException("Sewing machine owner omitted its outcome");
                if (sewOutcome.Result == LocalRandomBoxStatus.LeaseLost)
                    throw new ProtocolException("Sewing machine account owner is retired");

                byte[] sewReply;
                if (sewOutcome.Result == LocalRandomBoxStatus.Opened)
                {
                    byte[]? rewardRow188 = sewOutcome.StackableReward is { } stkRow
                        ? Client110MallGiftPackets.ExpandItemRow188(
                            LocalEquipmentSelectionPackets.NativeRow(
                                LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(stkRow) with { CountOrQuality = stkRow.Count })))
                        : sewOutcome.AvatarReward is { } avRow
                            ? Client110MallGiftPackets.SpecialItemRow188(LocalSpecialAssetsModule.ItemView(avRow))
                            : null;
                    sewReply = rewardRow188 is not null
                        ? Client110MallGiftPackets.FateBoxAccepted188(request.BoxSlot, request.KeySlot, [rewardRow188])
                        : LocalRandomBoxPackets.Rejected();
                }
                else
                {
                    sewReply = LocalRandomBoxPackets.Rejected();
                }

                await SendAckAsync(context, Client110MallGiftPackets.RandomBoxSingleOpcode, packet.Sequence, sewReply, token);
                if (sewOutcome.Assets is { } sewAssets)
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, snapshotAssets, sewAssets, token);
                if (sewOutcome.Result == LocalRandomBoxStatus.Opened
                    && sewOutcome.AvatarReward is not null
                    && sewOutcome.Account.Selected is { } updatedChar)
                {
                    await SendNoticeAsync(context, 13, packet.Sequence,
                        Client110FestivalItemsModule.AvatarBagPacket188(updatedChar), token);
                }

                await context.RecordResultAsync("Client110SewingMachine" + sewOutcome.Result, sewOutcome.Reason);
                return new("Client110SewingMachine" + sewOutcome.Result, sewOutcome.Reason);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalRandomBoxOpenCommand(packet.Sequence, request.BoxSlot, boxTemplateId, request.KeySlot, keyTemplateId, 1), token);
            var outcome = effect.Outcome as LocalRandomBoxOutcome
                ?? throw new ProtocolException("Random-box single owner omitted its outcome");
            if (outcome.Result == LocalRandomBoxStatus.LeaseLost)
                throw new ProtocolException("Random-box single account owner is retired");

            byte[] reply = outcome.Result == LocalRandomBoxStatus.Opened
                ? Client110MallGiftPackets.FateBoxAccepted188(
                    request.BoxSlot,
                    request.KeySlot,
                    outcome.Rewards.Select(row =>
                        LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(row) with { CountOrQuality = row.Count })).ToArray())
                : LocalRandomBoxPackets.Rejected();

            await SendAckAsync(context, Client110MallGiftPackets.RandomBoxSingleOpcode, packet.Sequence, reply, token);
            if (outcome.Assets is { } assets)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, snapshotAssets, assets, token);

            await context.RecordResultAsync("Client110RandomBoxSingle" + outcome.Result, outcome.Reason);
            return new("Client110RandomBoxSingle" + outcome.Result, outcome.Reason);
        }
    }


    private static bool IsFateBoxRequest(
        WirePacket packet,
        RouteContext context,
        ILocalFateCatalog? fate,
        ILocalFateRewardBoxCatalog? fateRewards)
    {
        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        var assets = snapshot.Get<LocalAssetsSnapshot>();
        if (account?.Selected is { } selected && assets?.Current(account) == true
            && snapshot.Get<LocalFateBoxReplay>() is { } replay
            && replay.Owner == account.OwnerGuid && replay.Epoch == account.Epoch
            && replay.CharacterId == selected.Id && replay.Sequence == packet.Sequence
            && replay.Revision == assets.Revision && replay.AccountRevision == assets.AccountRevision)
        {
            return true;
        }
        if (packet.Body.Length < 2 || assets is null)
            return false;
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body);
        var source = LocalItemRules.All(assets).SingleOrDefault(row => row.Location == 0 && row.Slot == slot);
        return source is not null
            && (fate?.Definition?.StageBoxes.ContainsKey(source.Template.TemplateId) == true
                || fateRewards?.Definition?.Boxes.ContainsKey(source.Template.TemplateId) == true);
    }


    private static Client110BoxReward[] BuildBoxRewards(LocalCommerceOutcome outcome, LocalAssetsSnapshot assets)
    {
        var allItems = LocalItemRules.All(assets);
        var rewards = new List<Client110BoxReward>();
        var grants = outcome.Grants.IsDefault ? ImmutableArray<LocalAssetGrantResult>.Empty : outcome.Grants;
        var specialGrants = outcome.GiftSpecialGrants.IsDefault ? ImmutableArray<LocalSpecialAsset>.Empty : outcome.GiftSpecialGrants;

        if (!outcome.GiftRewards.IsDefaultOrEmpty)
        {
            var ordinary = allItems.ToDictionary(row => row.InstanceId);
            var grantedById = grants
                .Where(g => ordinary[g.InstanceId].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.WeiyangCompass))
                .GroupBy(g => g.TemplateId)
                .ToDictionary(g => g.Key, g => new Queue<LocalItemAsset>(g.Select(row => ordinary[row.InstanceId])));
            var specialById = specialGrants
                .GroupBy(s => s.Template.TemplateId)
                .ToDictionary(g => g.Key, g => new Queue<LocalSpecialAsset>(g));

            foreach (var reward in outcome.GiftRewards)
            {
                if (reward.Wallet is { } wallet)
                {
                    if (wallet.Gold > 0)
                        rewards.Add(new Client110BoxReward(0, (uint)wallet.Gold, 0, 0));
                    if (wallet.Coin > 0)
                        rewards.Add(new Client110BoxReward(1, (uint)wallet.Coin, 0, 0));
                    continue;
                }

                byte attach = outcome.GiftRewardAttachTypes.GetValueOrDefault(reward.TemplateId, reward.AttachType);
                if (reward.Template is { Kind: LocalItemKind.Stackable or LocalItemKind.WeiyangCompass })
                {
                    rewards.Add(new Client110BoxReward(reward.TemplateId, reward.Count, attach, 0));
                }
                else
                {
                    for (uint n = 0; n < reward.Count; n++)
                    {
                        uint quantity;
                        if (reward.SpecialProduct is { } special)
                        {
                            if (!specialById.TryGetValue(reward.TemplateId, out var queue) || !queue.TryDequeue(out var row))
                                throw new ProtocolException("110CN gift result omitted a committed special instance");
                            quantity = special.Template.Kind == LocalSpecialItemKind.Avatar
                                ? 1u
                                : row.Pet?.NativeSerial ?? row.Attributes.QualitySeed;
                        }
                        else
                        {
                            if (!grantedById.TryGetValue(reward.TemplateId, out var queue) || !queue.TryDequeue(out var row))
                                throw new ProtocolException("110CN gift result omitted a committed equipment instance");
                            quantity = row.Attributes.QualitySeed;
                        }
                        rewards.Add(new Client110BoxReward(reward.TemplateId, quantity, attach, 0));
                    }
                }
            }
            return rewards.ToArray();
        }

        foreach (var grant in grants)
        {
            var item = allItems.Single(r => r.InstanceId == grant.InstanceId);
            uint quantity = item.Template.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass
                ? grant.Granted
                : item.Attributes.QualitySeed;
            byte attach = outcome.GiftRewardAttachTypes.GetValueOrDefault(grant.TemplateId, (byte)0);
            rewards.Add(new Client110BoxReward(grant.TemplateId, quantity, attach, 0));
        }
        foreach (var special in specialGrants)
        {
            uint quantity = special.Template.Kind == LocalSpecialItemKind.Avatar
                ? 1u
                : special.Pet?.NativeSerial ?? special.Attributes.QualitySeed;
            byte attach = outcome.GiftRewardAttachTypes.GetValueOrDefault(special.Template.TemplateId, (byte)0);
            rewards.Add(new Client110BoxReward(special.Template.TemplateId, quantity, attach, 0));
        }
        if (outcome.GiftGold > 0)
            rewards.Add(new Client110BoxReward(0, outcome.GiftGold, 0, 0));
        if (outcome.GiftCoins > 0)
            rewards.Add(new Client110BoxReward(1, outcome.GiftCoins, 0, 0));

        return rewards.ToArray();
    }

}
