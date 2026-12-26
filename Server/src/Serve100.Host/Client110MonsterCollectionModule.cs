using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110MonsterCollectionSupport(Client110MonsterCollectionResourceLoader? Loader)
{
    public Client110MonsterCollectionCatalog? Catalog => Loader?.Catalog;

    public static Client110MonsterCollectionSupport Load(PvfResourceProvider pvf)
    {
        try { return new(Client110MonsterCollectionResources.Load(pvf)); }
        catch (FileNotFoundException) { return new(Loader: null); }
    }
}

internal sealed class Client110MonsterCollectionModule(Client110MonsterCollectionCatalog? catalog) : IFrameHandler
{
    public const uint AddMonsterPieceAction507 = 321;

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(Client110MonsterCollectionCatalog? catalog)
    {
        var handler = LocalSessionProjectionGate.Serialize(new Client110MonsterCollectionModule(catalog));
        yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110MonsterCollectionPackets.ConversionOpcode), handler);
        yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110MonsterCollectionPackets.UpgradeOpcode), handler);
        yield return new(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110MonsterCollectionPackets.GroupRewardOpcode), handler);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        return packet.Opcode switch
        {
            Client110MonsterCollectionPackets.ConversionOpcode => await HandleConversionAsync(packet, context, token),
            Client110MonsterCollectionPackets.UpgradeOpcode => await HandleUpgradeAsync(packet, context, token),
            Client110MonsterCollectionPackets.GroupRewardOpcode => await HandleGroupRewardAsync(packet, context, token),
            _ => new("Client110MonsterCollectionRejected", $"Unexpected opcode {packet.Opcode}")
        };
    }

    private async ValueTask<RouteResult> HandleConversionAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110MonsterConversionRequest req;
        try { req = Client110MonsterCollectionPackets.ReadConversion(packet.Body); }
        catch (ProtocolException ex)
        {
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(3), token);
            return new("Client110MonsterCollectionRejected", ex.Message);
        }

        var effect = await context.Session.SubmitAsync(
            new Client110MonsterCollectionConvertCommand(req.Mode, req.CollectionNo, req.PieceNo, req.Count), token);
        if (effect.Outcome is not Client110MonsterCollectionOutcome outcome || outcome.Error != 0)
        {
            ushort err = effect.Outcome is Client110MonsterCollectionOutcome o ? o.Error : (ushort)3;
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(err), token);
            return new("Client110MonsterCollectionRejected", (effect.Outcome as Client110MonsterCollectionOutcome)?.Reason ?? err.ToString());
        }

        await SendPieceUpdateAndMonsterAsync(context, packet.Sequence, outcome, catalog, token);
        await SendAckAsync(context, packet.Opcode, packet.Sequence,
            Client110MonsterCollectionPackets.ConversionAck(outcome.ConversionResultFlag), token);
        return new("Client110MonsterCollectionConverted", $"mode={req.Mode}; col={req.CollectionNo}; piece={req.PieceNo}; flag={outcome.ConversionResultFlag}");
    }

    private async ValueTask<RouteResult> HandleUpgradeAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110MonsterUpgradeRequest req;
        try { req = Client110MonsterCollectionPackets.ReadUpgrade(packet.Body); }
        catch (ProtocolException ex)
        {
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(3), token);
            return new("Client110MonsterCollectionRejected", ex.Message);
        }

        var effect = await context.Session.SubmitAsync(new Client110MonsterCollectionUpgradeCommand(req.CollectionNo), token);
        if (effect.Outcome is not Client110MonsterCollectionOutcome outcome || outcome.Error != 0)
        {
            ushort err = effect.Outcome is Client110MonsterCollectionOutcome o ? o.Error : (ushort)3;
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(err), token);
            return new("Client110MonsterCollectionRejected", (effect.Outcome as Client110MonsterCollectionOutcome)?.Reason ?? err.ToString());
        }

        await SendSingleMonsterUpdateAsync(context, packet.Sequence, req.CollectionNo, outcome.State, catalog, token);
        await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.SimpleAck(), token);
        return new("Client110MonsterCollectionUpgraded", $"col={req.CollectionNo}; grade={outcome.State.GetMonster(req.CollectionNo).Grade}");
    }

    private async ValueTask<RouteResult> HandleGroupRewardAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110MonsterGroupRewardRequest req;
        try { req = Client110MonsterCollectionPackets.ReadGroupReward(packet.Body); }
        catch (ProtocolException ex)
        {
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(3), token);
            return new("Client110MonsterCollectionRejected", ex.Message);
        }

        var effect = await context.Session.SubmitAsync(new Client110MonsterCollectionGroupRewardCommand(req.GroupNo, req.RewardStep), token);
        if (effect.Outcome is not Client110MonsterCollectionOutcome outcome || outcome.Error != 0)
        {
            ushort err = effect.Outcome is Client110MonsterCollectionOutcome o ? o.Error : (ushort)3;
            await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.Reject(err), token);
            return new("Client110MonsterCollectionRejected", (effect.Outcome as Client110MonsterCollectionOutcome)?.Reason ?? err.ToString());
        }

        if (!outcome.SentByMail && outcome.BeforeAssets is not null && outcome.Assets is not null)
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
        else if (outcome.SentByMail)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("背包已满，怪物图鉴奖励已发送至邮箱。")), token);

        var claimed = outcome.State.GetClaimedSteps(req.GroupNo).ToArray();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110MonsterCollectionPackets.UpdateGroupRewardInfoNoticeOpcode, packet.Sequence,
            Client110MonsterCollectionPackets.UpdateGroupRewardInfoNotice(new(req.GroupNo, claimed))), token);
        await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110MonsterCollectionPackets.SimpleAck(), token);
        return new("Client110MonsterCollectionGroupRewarded", $"group={req.GroupNo}; step={req.RewardStep}; mail={outcome.SentByMail}");
    }

    public static async ValueTask<RouteResult> HandleUsePieceItem507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        Client110MonsterCollectionCatalog? catalog,
        CancellationToken token,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false)
    {
        var effect = await context.Session.SubmitAsync(new Client110MonsterPieceUseItemCommand(dto.Slot, dto.Action), token);
        if (effect.Outcome is not Client110MonsterCollectionOutcome outcome || outcome.Error != 0)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Rejected(dto)), token);
            return new("Client110MonsterPieceUseRejected", (effect.Outcome as Client110MonsterCollectionOutcome)?.Reason ?? "Rejected");
        }

        await SendPieceUpdateAndMonsterAsync(context, sequence, outcome, catalog, token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
            Client110FestivalItemsPackets.ItemActionOpcode, sequence, LocalQuestTicketPackets.Accepted(dto)), token);
        if (outcome.BeforeAssets is not null && outcome.Assets is not null)
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, sequence, outcome.BeforeAssets, outcome.Assets, token);
        await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
            context, sequence, quests, LocalQuestsRules.IsClient110UseMonsterPieceQuest, token, unlockSpecialChannelQuests);
        return new("Client110MonsterPieceUsed", $"slot={dto.Slot}; col={outcome.UpdatedCollectionNo}");
    }

    public static async ValueTask TryGrantDungeonKillDropAsync(
        RouteContext context,
        ushort sequence,
        uint dungeonId,
        byte difficulty,
        uint monsterCode,
        Client110MonsterCollectionResourceLoader? loader,
        CancellationToken token)
    {
        if (loader is null) return;
        var catalog = loader.Catalog;
        if (!catalog.DungeonMonsterToCollections.TryGetValue((dungeonId, monsterCode), out var collectionNos))
            return;

        foreach (int colNo in collectionNos)
        {
            if (!catalog.Monsters.TryGetValue(colNo, out var monster) || monster.DropDataNo <= 0)
                continue;
            var table = loader.ResolveDropTable(monster.DropDataNo, dungeonId, difficulty);
            if (table is null) continue;
            var hit = Client110MonsterCollectionRules.RollDungeonDrop(table);
            if (hit is null) continue;

            var effect = await context.Session.SubmitAsync(
                new Client110MonsterPieceGrantCommand(hit.PieceNo, 1, Client110MonsterCollectionPackets.PieceSourceAcquire), token);
            if (effect.Outcome is Client110MonsterCollectionOutcome { Error: 0 } outcome)
                await SendPieceUpdateAndMonsterAsync(context, sequence, outcome, catalog, token);
        }
    }

    public static async ValueTask ProjectTownAsync(
        RouteContext context,
        ushort sequence,
        Client110MonsterCollectionCatalog? catalog,
        CancellationToken token)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return;
        var effect = await context.Session.SubmitAsync(new Client110MonsterCollectionSyncCommand(), token);
        if (effect.Outcome is not Client110MonsterCollectionOutcome { Error: 0 } outcome)
            return;

        var monsterEntries = new List<Client110MonsterCollectionEntryWire>(outcome.State.Monsters.Count);
        foreach (var (colNo, prog) in outcome.State.Monsters)
            monsterEntries.Add(BuildMonsterWire(colNo, prog, catalog));

        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110MonsterCollectionPackets.InfoNoticeOpcode, sequence,
            Client110MonsterCollectionPackets.InfoNotice(monsterEntries)), token);

        var groupEntries = new List<Client110MonsterGroupRewardWire>(outcome.State.ClaimedGroupRewards.Count);
        foreach (var (groupNo, steps) in outcome.State.ClaimedGroupRewards)
        {
            if (steps.Count > 0)
                groupEntries.Add(new(groupNo, steps.ToArray()));
        }
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110MonsterCollectionPackets.GroupRewardInfoNoticeOpcode, sequence,
            Client110MonsterCollectionPackets.GroupRewardInfoNotice(groupEntries)), token);
    }

    private static async ValueTask SendPieceUpdateAndMonsterAsync(
        RouteContext context,
        ushort sequence,
        Client110MonsterCollectionOutcome outcome,
        Client110MonsterCollectionCatalog? catalog,
        CancellationToken token)
    {
        if (!outcome.PieceDeltas.IsDefaultOrEmpty || outcome.ReturnedPieceCount > 0)
        {
            var wireDeltas = outcome.PieceDeltas.IsDefaultOrEmpty
                ? Array.Empty<Client110MonsterPieceDeltaWire>()
                : outcome.PieceDeltas.Select(d => new Client110MonsterPieceDeltaWire(d.CollectionNo, d.PieceNo, d.DeltaCount, d.SourceType)).ToArray();
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                Client110MonsterCollectionPackets.UpdatePieceDataNoticeOpcode, sequence,
                Client110MonsterCollectionPackets.UpdatePieceDataNotice(wireDeltas, outcome.ReturnedPieceCount)), token);
        }

        if (outcome.FailedPieceNo > 0 && outcome.FailedPieceCount > 0)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                Client110MonsterCollectionPackets.FailedGetPieceNoticeOpcode, sequence,
                Client110MonsterCollectionPackets.FailedGetPieceNotice(outcome.FailedPieceNo, outcome.FailedPieceCount)), token);
        }

        if (outcome.UpdatedCollectionNo > 0)
            await SendSingleMonsterUpdateAsync(context, sequence, outcome.UpdatedCollectionNo, outcome.State, catalog, token);
    }

    private static ValueTask SendSingleMonsterUpdateAsync(
        RouteContext context,
        ushort sequence,
        int collectionNo,
        Client110MonsterCollectionState state,
        Client110MonsterCollectionCatalog? catalog,
        CancellationToken token)
    {
        var entry = BuildMonsterWire(collectionNo, state.GetMonster(collectionNo), catalog);
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110MonsterCollectionPackets.UpdateInfoNoticeOpcode, sequence,
            Client110MonsterCollectionPackets.UpdateInfoNotice(entry)), token);
    }

    private static Client110MonsterCollectionEntryWire BuildMonsterWire(
        int collectionNo,
        Client110MonsterCollectionProgress progress,
        Client110MonsterCollectionCatalog? catalog)
    {
        var list = new List<(int PieceNo, int Count)>();
        if (catalog is not null && catalog.PiecesByCollection.TryGetValue(collectionNo, out var defs))
        {
            foreach (var def in defs)
                list.Add((def.No, progress.Pieces.TryGetValue(def.No, out int q) ? q : 0));
        }
        else
        {
            foreach (var kv in progress.Pieces)
                list.Add((kv.Key, kv.Value));
        }
        return new(collectionNo, progress.Grade, list);
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);
}

internal sealed class Client110ItemDictionaryBookmarkModule(ILocalQuestCatalog? quests = null, bool unlockSpecialChannelQuests = false) : IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        ILocalQuestCatalog? quests = null, bool unlockSpecialChannelQuests = false)
    {
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110ItemDictionaryBookmarkPackets.RequestOpcode),
            LocalSessionProjectionGate.Serialize(new Client110ItemDictionaryBookmarkModule(quests, unlockSpecialChannelQuests)));
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110ItemDictionaryBookmarkRequest req;
        try { req = Client110ItemDictionaryBookmarkPackets.ReadRequest(packet.Body); }
        catch (ProtocolException ex) { return new("Client110ItemDictionaryBookmarkRejected", ex.Message); }

        var effect = await context.Session.SubmitAsync(
            new Client110ItemDictionaryBookmarkCommand(req.Operation, req.Category, req.ItemId, req.Flag), token);
        if (effect.Outcome is not Client110ItemDictionaryBookmarkOutcome { Error: 0 } outcome)
            return new("Client110ItemDictionaryBookmarkRejected", (effect.Outcome as Client110ItemDictionaryBookmarkOutcome)?.Reason ?? "Rejected");

        await SendListNoticeAsync(context, packet.Sequence, outcome.State, token);
        await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
            context, packet.Sequence, quests,
            q => LocalQuestsRules.IsClient110EncyclopediaBookmarkQuest(q)
                || LocalQuestsRules.IsClient110EquipmentSystemQuest(q, 19),
            token, unlockSpecialChannelQuests);
        return new("Client110ItemDictionaryBookmarkUpdated", $"op={req.Operation}; cat={req.Category}; item={req.ItemId}");
    }

    public static async ValueTask ProjectTownAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return;
        var effect = await context.Session.SubmitAsync(new Client110ItemDictionaryBookmarkSyncCommand(), token);
        if (effect.Outcome is Client110ItemDictionaryBookmarkOutcome { Error: 0 } outcome)
            await SendListNoticeAsync(context, sequence, outcome.State, token);
    }

    private static ValueTask SendListNoticeAsync(
        RouteContext context,
        ushort sequence,
        Client110ItemDictionaryBookmarkState state,
        CancellationToken token)
    {
        var rows = new List<(short Category, IReadOnlyList<uint> ItemIds)>(state.Categories.Count);
        foreach (var (cat, items) in state.Categories)
            if (!items.IsEmpty) rows.Add((cat, items));
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110ItemDictionaryBookmarkPackets.ListNoticeOpcode, sequence,
            Client110ItemDictionaryBookmarkPackets.ListNotice(rows)), token);
    }
}
