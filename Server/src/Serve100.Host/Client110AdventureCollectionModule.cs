using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110AdventureCollectionSupport(Client110AdventureCollectionCatalog? Catalog)
{
    public static Client110AdventureCollectionSupport Load(PvfResourceProvider pvf)
    {
        try { return new(Client110AdventureCollectionResources.Load(pvf)); }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal sealed class Client110AdventureCollectionModule(ILocalQuestCatalog? quests) : IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(ILocalQuestCatalog? quests = null)
    {
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110AdventureCollectionPackets.RequestOpcode),
            LocalSessionProjectionGate.Serialize(new Client110AdventureCollectionModule(quests)));
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110AdventureCollectionRequest request;
        try
        {
            request = Client110AdventureCollectionPackets.ReadRequest(packet.Body);
        }
        catch (ProtocolException ex)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", ex.Message);
        }

        if (request.Operation != 0)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", $"Unsupported op={request.Operation}");
        }

        var effect = await context.Session.SubmitAsync(
            new Client110AdventureCollectionRegisterCommand(request.CollectionType, request.InventoryLocation, request.Slot),
            token);
        if (effect.Outcome is not Client110AdventureCollectionOutcome outcome)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", "Missing outcome");
        }

        if (outcome.Error != 0)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(outcome.Error), token);
            return new("Client110AdventureCollectionRejected", outcome.Reason ?? outcome.Error.ToString());
        }

        if (outcome.BeforeAssets is not null && outcome.Assets is not null)
        {
            if (outcome.TouchedOrdinaryBag)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
            if (outcome.TouchedAccountCargo)
                await Client110AssetsSkillsModule.ProjectAccountCargoChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
        }
        if (outcome.SentRewardsByMail)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("背包已满，冒险图鉴奖励已发送至邮箱。")), token);
        }

        await SendNoticeForTypeAsync(context, packet.Sequence, request.CollectionType, outcome.State, token);
        if (request.CollectionType == Client110AdventureCollectionPackets.EquipCollectionType)
            await AdvanceEquipQuestsAsync(context, packet.Sequence, quests, outcome.State, token);
        await SendAckAsync(context, packet.Sequence,
            Client110AdventureCollectionPackets.Ack(0, request.CollectionType, outcome.RegisteredItemId), token);
        return new("Client110AdventureCollectionRegistered", $"type={request.CollectionType}; item={outcome.RegisteredItemId}");
    }

    public static async ValueTask ProjectTownAsync(RouteContext context, ushort sequence, CancellationToken token, ILocalQuestCatalog? quests = null)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return;
        var effect = await context.Session.SubmitAsync(new Client110AdventureCollectionSyncCommand(), token);
        if (effect.Outcome is not Client110AdventureCollectionOutcome { Error: 0 } outcome)
            return;
        await SendNoticeForTypeAsync(context, sequence, Client110AdventureCollectionPackets.CardCollectionType, outcome.State, token);
        await SendNoticeForTypeAsync(context, sequence, Client110AdventureCollectionPackets.EquipCollectionType, outcome.State, token);
        await AdvanceEquipQuestsAsync(context, sequence, quests, outcome.State, token);
    }

    internal static async ValueTask AdvanceEquipQuestsAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        Client110AdventureCollectionState state,
        CancellationToken token)
    {
        if (quests is null)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || !LocalEntryRules.Owns(account, context.Session.Id))
            return;
        var (items, _) = state.ForType(Client110AdventureCollectionPackets.EquipCollectionType);
        var registered = items.ToImmutableHashSet();
        bool changed = false;
        foreach (var pair in character.Gameplay.Quests.Active)
        {
            var quest = quests.Get(pair.Key);
            if (quest is null || !Client110AdventureCollectionQuestRules.RegistersEquipItem(quest, registered))
                continue;
            if (pair.Value.Remaining.IsDefaultOrEmpty || pair.Value.Remaining[0] == 0)
                continue;
            var effect = await context.Session.SubmitAsync(new LocalQuestTriggerCommand(quest.Id, 0, 0), token);
            if (effect.Outcome is LocalGameplayOutcome
                {
                    Result: LocalGameplayStatus.Progressed or LocalGameplayStatus.Unchanged,
                    Account.Selected: { } updated
                })
            {
                character = updated;
                changed = true;
            }
        }
        if (changed)
            await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context, sequence, character, quests, null, token);
    }

    private static ValueTask SendNoticeForTypeAsync(
        RouteContext context,
        ushort sequence,
        int collectionType,
        Client110AdventureCollectionState state,
        CancellationToken token)
    {
        var (items, groups) = state.ForType(collectionType);
        return context.SendAsync(
            PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                0,
                Client110AdventureCollectionPackets.NoticeOpcode,
                sequence,
                Client110AdventureCollectionPackets.Notice(collectionType, items.ToArray(), groups.ToArray())),
            token);
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                1,
                Client110AdventureCollectionPackets.RequestOpcode,
                sequence,
                body),
            token);
}
