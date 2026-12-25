using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Dungeon & Life (魔界农场 / 地下城与生活) full persistent gameplay module:
///   C1908..C1926 + N2084, N2085, N2086, N2087, N2089, N2090, N2092, N2094, N2095, N2096.
/// </summary>
public sealed class Client110DungeonAndLifeModule(IClient110DungeonAndLifeStore store)
{
    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return Route(Client110DungeonAndLifePackets.RemoveTreeOpcode, new RemoveTreeHandler(store));
        yield return Route(Client110DungeonAndLifePackets.ConvertItemsOpcode, new ConvertItemsHandler(store));
        yield return Route(Client110DungeonAndLifePackets.MoveItemSlotOpcode, new MoveItemSlotHandler(store));
        yield return Route(Client110DungeonAndLifePackets.ExpandInvenSlotOpcode, new ExpandInvenSlotHandler(store));
        yield return Route(Client110DungeonAndLifePackets.DonateItemsOpcode, new DonateItemsHandler(store));
        yield return Route(Client110DungeonAndLifePackets.RequestNpcOpcode, new RequestNpcHandler(store));
        yield return Route(Client110DungeonAndLifePackets.CollectionOfPlantsOpcode, new CollectPlantHandler(store));
        yield return Route(Client110DungeonAndLifePackets.GetMissionRewardOpcode, new GetMissionRewardHandler(store));
        yield return Route(Client110DungeonAndLifePackets.SetClothesForNpcOpcode, new SetNpcClothesHandler(store));
        yield return Route(Client110DungeonAndLifePackets.UseFountainOpcode, new UseFountainHandler(store));
        yield return Route(Client110DungeonAndLifePackets.SummonNpcOpcode, new SummonNpcHandler(store));
        yield return Route(Client110DungeonAndLifePackets.GetRewardFromFountainOpcode, new GetRewardFromFountainHandler(store));
        yield return Route(Client110DungeonAndLifePackets.GetFountainBuffOpcode, new GetFountainBuffHandler(store));
        yield return Route(Client110DungeonAndLifePackets.BuildOpcode, new BuildHandler(store));
        yield return Route(Client110DungeonAndLifePackets.ItemManufacturerOpcode, new CraftHandler(store));
        yield return Route(Client110DungeonAndLifePackets.CropsOpcode, new CropsHandler(store));
        yield return Route(Client110DungeonAndLifePackets.ShopOpcode, new ShopHandler(store));
        yield return Route(Client110DungeonAndLifePackets.FishingOpcode, new FishingHandler(store));
    }

    public static async ValueTask ProjectEntryAsync(
        RouteContext context,
        ushort sequence,
        IClient110DungeonAndLifeStore store,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var now = DateTimeOffset.UtcNow;
        var state = await store.MutateAsync(
            account.Account,
            s => Client110DungeonAndLifeRules.EnsureInitializedAndRefresh(s, now),
            token);

        await SendBuildInfoAsync(context, sequence, state, token);
        await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.GoldNotice(state.FarmGold), token);
        await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.PlayPointNotice(state.PlayPoint), token);
        await SendInvenFullAsync(context, sequence, state, token);
        await SendMissionsFullAsync(context, sequence, state, token);
        await SendFountainDataAsync(context, sequence, state, token);
        await SendNoticeAsync(context, Client110DungeonAndLifePackets.TownBeautyEffectsNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.TownBeautyEffectsNotice(), token);
        await SendCropsAsync(context, sequence, state, token);
        await SendNoticeAsync(context, Client110DungeonAndLifePackets.DailyRandomNpcNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.DailyRandomNpcNotice(state.DailyRandomNpc0, state.DailyRandomNpc1), token);
    }

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendBuildInfoAsync(
        RouteContext context,
        ushort sequence,
        Client110DungeonAndLifeState state,
        CancellationToken token)
    {
        var buildings = state.Buildings.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlBuildingWireRow>()
            : state.Buildings.Select(b => new Client110DnlBuildingWireRow(
                b.BuildingId, b.PosX, b.PosY, b.Level, b.Field10, b.Field14, b.IsStored)).ToArray();
        var decos = state.Decorations.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlDecorationWireRow>()
            : state.Decorations.Select(d => new Client110DnlDecorationWireRow(
                d.DecoId, d.PosX, d.PosY, d.ExtraParam)).ToArray();
        var trees = state.RemovedTrees.IsDefaultOrEmpty
            ? Array.Empty<byte>()
            : state.RemovedTrees.ToArray();
        var plots = state.Plots.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlPlotWireRow>()
            : state.Plots.Select(p => new Client110DnlPlotWireRow(p.PlotIndex, p.CropId, p.SubState)).ToArray();
        byte[] body = Client110DungeonAndLifePackets.BuildInfoNotice(
            state.FarmScore,
            state.AppearanceSlot0,
            state.AppearanceSlot1,
            state.AppearanceSlot2,
            buildings,
            decos,
            trees,
            state.FieldLevel,
            plots,
            state.FieldAttr34);
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.BuildInfoNoticeOpcode, sequence, body, token);
    }

    private static ValueTask SendInvenFullAsync(RouteContext context, ushort sequence, Client110DungeonAndLifeState state, CancellationToken token)
    {
        var items = state.StorageItems.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlStorageItemWireRow>()
            : state.StorageItems.Select(x => new Client110DnlStorageItemWireRow(x.ItemId, x.Slot, x.Count, x.ValA, x.ValB)).ToArray();
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.InvenItemNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.InvenItemNotice(state.StorageExpandLevel, items), token);
    }

    private static ValueTask SendInvenUpdateAsync(RouteContext context, ushort sequence, Client110DungeonAndLifeState state, CancellationToken token)
    {
        var items = state.StorageItems.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlStorageItemWireRow>()
            : state.StorageItems.Select(x => new Client110DnlStorageItemWireRow(x.ItemId, x.Slot, x.Count, x.ValA, x.ValB)).ToArray();
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.UpdateInvenItemNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.UpdateInvenItemNotice(state.StorageExpandLevel, items), token);
    }

    private static ValueTask SendMissionsFullAsync(RouteContext context, ushort sequence, Client110DungeonAndLifeState state, CancellationToken token)
    {
        var rows = state.DailyMissions.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlMissionWireRow>()
            : state.DailyMissions.Select(m => new Client110DnlMissionWireRow(m.MissionId, m.State)).ToArray();
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.MissionDataNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.MissionDataFullNotice(rows), token);
    }

    private static ValueTask SendFountainDataAsync(RouteContext context, ushort sequence, Client110DungeonAndLifeState state, CancellationToken token)
    {
        var summoned = state.SummonedNpcIds.IsDefaultOrEmpty ? Array.Empty<uint>() : state.SummonedNpcIds.ToArray();
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.FountainDataNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.FountainDataNotice(summoned, state.FountainDailyLike, state.FountainTotalLike), token);
    }

    private static ValueTask SendCropsAsync(RouteContext context, ushort sequence, Client110DungeonAndLifeState state, CancellationToken token)
    {
        var rows = state.Crops.IsDefaultOrEmpty
            ? Array.Empty<Client110DnlCropWireRow>()
            : state.Crops.Select(c => new Client110DnlCropWireRow(c.PlotIndex, c.CropId, c.FinishTime, c.Flag)).ToArray();
        return SendNoticeAsync(context, Client110DungeonAndLifePackets.CropsNoticeOpcode, sequence,
            Client110DungeonAndLifePackets.CropsNotice(rows), token);
    }

    private static bool TryGetAuthenticatedAccount(RouteContext context, out string accountName)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
        {
            accountName = string.Empty;
            return false;
        }
        accountName = account.Account;
        return true;
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private sealed class BuildHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110PreferencePackets.ReadDungeonAndLifeBuild(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeBuildRejected(1), token);
                await context.RecordResultAsync("Client110DungeonAndLifeBuildRejected", "unauthenticated");
                return new("Client110DungeonAndLifeBuildRejected", "unauthenticated");
            }

            if (req.Action is < 1 or > 4 || req.BuildCategory is < 1 or > 3)
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeBuildRejected(1), token);
                string rejected = $"action={req.Action}; cat={req.BuildCategory}";
                await context.RecordResultAsync("Client110DungeonAndLifeBuildRejected", rejected);
                return new("Client110DungeonAndLifeBuildRejected", rejected);
            }

            byte isUpgradeFlag = 0;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, flag) = Client110DungeonAndLifeRules.ApplyBuild(
                    state, req.Action, req.BuildCategory,
                    req.Slot0Id, req.Slot1Id, req.Slot2Id,
                    req.ObjectId, req.PosX, req.PosY, req.OldPosX, req.OldPosY);
                isUpgradeFlag = flag;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.BuildOpcode, packet.Sequence,
                Client110PreferencePackets.DungeonAndLifeBuildAccepted(req, isUpgradeFlag), token);
            if (isUpgradeFlag != 0)
            {
                await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            }
            string detail = $"action={req.Action}; cat={req.BuildCategory}; obj={req.ObjectId}; pos=({req.PosX},{req.PosY}); upgrade={isUpgradeFlag}";
            await context.RecordResultAsync("Client110DungeonAndLifeBuildAccepted", detail);
            return new("Client110DungeonAndLifeBuildAccepted", detail);
        }
    }

    private sealed class RemoveTreeHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte treeId = Client110DungeonAndLifePackets.ReadRemoveTree(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.RemoveTreeOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.RemoveTreeRejected(1), token);
                await context.RecordResultAsync("Client110DungeonAndLifeRemoveTreeRejected", "unauthenticated");
                return new("Client110DungeonAndLifeRemoveTreeRejected", "unauthenticated");
            }

            await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyRemoveTree(state, treeId), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.RemoveTreeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.RemoveTreeAccepted(treeId), token);
            string detail = $"tree={treeId}";
            await context.RecordResultAsync("Client110DungeonAndLifeRemoveTreeAccepted", detail);
            return new("Client110DungeonAndLifeRemoveTreeAccepted", detail);
        }
    }

    private sealed class CollectPlantHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadCollectPlant(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.CollectionOfPlantsOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeCollectPlantRejected", "unauthenticated");
            }

            byte yieldCount = 0;
            bool missionUpdated = false;
            Client110DnlMission? updatedMission = null;
            int beforeCount = 0;
            var updated = await store.MutateAsync(accountName, state =>
            {
                beforeCount = state.Plots.IsDefault ? 0 : state.Plots.Length;
                var (next, y, mUpd, mVal) = Client110DungeonAndLifeRules.ApplyCollectPlant(
                    state, req.PosIndex, req.ObjectId, DateTimeOffset.UtcNow);
                yieldCount = y;
                missionUpdated = mUpd;
                updatedMission = mVal;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.CollectionOfPlantsOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.CollectPlantAccepted(req.PosIndex, req.ObjectId, yieldCount), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            if (missionUpdated && updatedMission is not null)
            {
                await SendNoticeAsync(context, Client110DungeonAndLifePackets.MissionDataNoticeOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.MissionDataUpdateNotice(updatedMission.MissionId, updatedMission.State), token);
            }
            if (beforeCount <= 1 && updated.Plots.Length > 1)
                await SendBuildInfoAsync(context, packet.Sequence, updated, token);

            string detail = $"pos={req.PosIndex}; obj={req.ObjectId}; yield={yieldCount}";
            await context.RecordResultAsync("Client110DungeonAndLifeCollectPlantAccepted", detail);
            return new("Client110DungeonAndLifeCollectPlantAccepted", detail);
        }
    }

    private sealed class ConvertItemsHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadConvertItems(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.ConvertItemsOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeConvertItemsRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyConvertItem(state, req.ConvertType, req.ItemId, req.Count, req.Slot), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.ConvertItemsOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.ConvertItemsAccepted(), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            return new("Client110DungeonAndLifeConvertItemsAccepted", $"type={req.ConvertType}; item={req.ItemId}; cnt={req.Count}");
        }
    }

    private sealed class MoveItemSlotHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadMoveItemSlot(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.MoveItemSlotOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeMoveSlotRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyMoveItemSlot(state, req.SrcSlot, req.ItemId, req.DstSlot), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.MoveItemSlotOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.MoveItemSlotAccepted(), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            return new("Client110DungeonAndLifeMoveSlotAccepted", $"src={req.SrcSlot}; dst={req.DstSlot}");
        }
    }

    private sealed class ExpandInvenSlotHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.ExpandInvenSlotOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeExpandInvenRejected", "unauthenticated");
            }

            byte expandLevel = 1;
            byte slotCount = 24;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, lvl, slots) = Client110DungeonAndLifeRules.ApplyExpandStorage(state);
                expandLevel = lvl;
                slotCount = slots;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.ExpandInvenSlotOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.ExpandInvenSlotAccepted(expandLevel, slotCount), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            return new("Client110DungeonAndLifeExpandInvenAccepted", $"level={expandLevel}; slots={slotCount}");
        }
    }

    private sealed class DonateItemsHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadDonateItems(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.DonateItemsOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeDonateRejected", "unauthenticated");
            }

            byte lvl = 0;
            ushort pts = 0;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, l, p) = Client110DungeonAndLifeRules.ApplyDonateItem(state, req.NpcId, req.ItemId);
                lvl = l;
                pts = p;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.DonateItemsOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.DonateItemsAccepted(req.NpcId, req.ItemId, lvl, pts), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeDonateAccepted", $"npc={req.NpcId}; item={req.ItemId}; pts={pts}");
        }
    }

    private sealed class RequestNpcHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadRequestNpc(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.RequestNpcOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeRequestNpcRejected", "unauthenticated");
            }

            (uint ItemId, byte Count)[] rewards = [];
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, r) = Client110DungeonAndLifeRules.ApplyRequestNpc(state, req.Action, req.NpcId, req.RequestIndex);
                rewards = r;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.RequestNpcOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.RequestNpcAccepted(req.Action, req.NpcId, req.RequestIndex, rewards), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeRequestNpcAccepted", $"npc={req.NpcId}; action={req.Action}");
        }
    }

    private sealed class GetMissionRewardHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte slotIdx = Client110DungeonAndLifePackets.ReadGetMissionReward(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.GetMissionRewardOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeMissionRewardRejected", "unauthenticated");
            }

            Client110DnlMission? claimed = null;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, c) = Client110DungeonAndLifeRules.ApplyClaimMissionReward(state, slotIdx);
                claimed = c;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.GetMissionRewardOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GetMissionRewardAccepted(), token);
            if (claimed is not null)
            {
                await SendNoticeAsync(context, Client110DungeonAndLifePackets.MissionDataNoticeOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.MissionDataUpdateNotice(claimed.MissionId, claimed.State), token);
            }
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeMissionRewardAccepted", $"slot={slotIdx}");
        }
    }

    private sealed class SetNpcClothesHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadSetClothesForNpc(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.SetClothesForNpcOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeSetClothesRejected", "unauthenticated");
            }

            await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplySetNpcClothes(state, req.NpcId, req.ClothesIndex), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.SetClothesForNpcOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.SetClothesForNpcAccepted(), token);
            return new("Client110DungeonAndLifeSetClothesAccepted", $"npc={req.NpcId}; clothes={req.ClothesIndex}");
        }
    }

    private sealed class UseFountainHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadUseFountain(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.UseFountainOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeUseFountainRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyUseFountain(state, req.Action, req.Param), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.UseFountainOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.UseFountainAccepted(req.Action, req.Param, req.Flag), token);
            await SendFountainDataAsync(context, packet.Sequence, updated, token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeUseFountainAccepted", $"action={req.Action}; param={req.Param}");
        }
    }

    private sealed class SummonNpcHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadSummonNpc(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.SummonNpcOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeSummonNpcRejected", "unauthenticated");
            }

            await store.ReadAsync(accountName, token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.SummonNpcOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.SummonNpcAccepted(req.Param0, req.Param1, req.Param2, 0), token);
            return new("Client110DungeonAndLifeSummonNpcAccepted", $"action={req.Action}");
        }
    }

    private sealed class GetRewardFromFountainHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.GetRewardFromFountainOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeFountainRewardRejected", "unauthenticated");
            }

            byte rewardCount = 0;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, cnt) = Client110DungeonAndLifeRules.ApplyClaimFountainReward(state);
                rewardCount = cnt;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.GetRewardFromFountainOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GetRewardFromFountainAccepted(rewardCount), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeFountainRewardAccepted", $"count={rewardCount}");
        }
    }

    private sealed class GetFountainBuffHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.GetFountainBuffOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeFountainBuffRejected", "unauthenticated");
            }

            await store.ReadAsync(accountName, token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.GetFountainBuffOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GetFountainBuffAccepted(), token);
            return new("Client110DungeonAndLifeFountainBuffAccepted", "ok");
        }
    }

    private sealed class CraftHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadItemManufacturer(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.ItemManufacturerOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeCraftRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyCraft(state, req.RecipeId, req.Count), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.ItemManufacturerOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.ItemManufacturerAccepted(req.RecipeId, req.Count), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeCraftAccepted", $"recipe={req.RecipeId}; cnt={req.Count}");
        }
    }

    private sealed class CropsHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadCrops(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.CropsOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeCropsRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyCrop(state, req.Action, req.PlotIndex, req.Param, DateTimeOffset.UtcNow), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.CropsOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.CropsAccepted(), token);
            await SendCropsAsync(context, packet.Sequence, updated, token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeCropsAccepted", $"action={req.Action}; plot={req.PlotIndex}");
        }
    }

    private sealed class ShopHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadShop(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.ShopOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeShopRejected", "unauthenticated");
            }

            var updated = await store.MutateAsync(accountName,
                state => Client110DungeonAndLifeRules.ApplyShopBuy(state, req.ItemId, req.Count), token);
            await SendAckAsync(context, Client110DungeonAndLifePackets.ShopOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.ShopAccepted(req.ShopId, req.ItemId, req.Count), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            return new("Client110DungeonAndLifeShopAccepted", $"shop={req.ShopId}; item={req.ItemId}; cnt={req.Count}");
        }
    }

    private sealed class FishingHandler(IClient110DungeonAndLifeStore store) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110DungeonAndLifePackets.ReadFishing(packet.Body);
            if (!TryGetAuthenticatedAccount(context, out string accountName))
            {
                await SendAckAsync(context, Client110DungeonAndLifePackets.FishingOpcode, packet.Sequence,
                    Client110DungeonAndLifePackets.Rejected(1), token);
                return new("Client110DungeonAndLifeFishingRejected", "unauthenticated");
            }

            uint fishId = 0;
            uint fishSize = 0;
            uint seed = req.Param0 ^ req.Param1 ^ (uint)Environment.TickCount;
            var updated = await store.MutateAsync(accountName, state =>
            {
                var (next, id, sz) = Client110DungeonAndLifeRules.ApplyFishing(state, seed);
                fishId = id;
                fishSize = sz;
                return next;
            }, token);

            await SendAckAsync(context, Client110DungeonAndLifePackets.FishingOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.FishingAccepted(1, fishId, fishSize), token);
            await SendInvenUpdateAsync(context, packet.Sequence, updated, token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.GoldNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.GoldNotice(updated.FarmGold), token);
            await SendNoticeAsync(context, Client110DungeonAndLifePackets.PlayPointNoticeOpcode, packet.Sequence,
                Client110DungeonAndLifePackets.PlayPointNotice(updated.PlayPoint), token);
            return new("Client110DungeonAndLifeFishingAccepted", $"fish={fishId}; size={fishSize}");
        }
    }
}
