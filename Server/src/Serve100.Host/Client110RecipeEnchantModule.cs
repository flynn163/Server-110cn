using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client110RecipeEnchantModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        LocalClient110WorkshopCatalog catalog,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false)
    {
        yield return new(RouteTableBuilder.GameKey(Client110RecipeEnchantPackets.RecipeOpcode), new Handler(catalog, quests, unlockSpecialChannelQuests));
        yield return new(RouteTableBuilder.GameKey(Client110RecipeEnchantPackets.PortableEnchantOpcode), new Handler(catalog, quests, unlockSpecialChannelQuests));
    }

    private sealed class Handler(
        LocalClient110WorkshopCatalog catalog,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            bool recipe = packet.Opcode == Client110RecipeEnchantPackets.RecipeOpcode;
            ValueTask Reply(byte[] body)
                => Client110FestivalItemsModule.SendAckAsync(context, packet.Opcode, packet.Sequence, body, token);
            async ValueTask<RouteResult> Reject(string? reason)
            {
                await Reply(Client110RecipeEnchantPackets.Rejected(recipe ? (ushort)4 : (ushort)19));
                return new("Client110RecipeEnchantRejected", reason);
            }

            SessionCommand command;
            try
            {
                if (before is null) return await Reject("No selected inventory");
                // Slot contents and the inventory revision can both change before a retry.
                // A freshly wrapped sequence, however, is a different operation.
                if (context.NativeRequestIsNew == false || context.NativeRequestPosition is { } position
                    && (position < 0 || unchecked((ushort)position) != packet.Sequence))
                    return await Reject("Stale native workshop request");
                var rows = LocalItemRules.All(before);
                LocalItemAsset Find(byte list, ushort slot) => rows.SingleOrDefault(row => row.Location == list && row.Slot == slot)
                    ?? throw new InvalidDataException("Requested recipe or enchant slot is empty");
                var previous = context.Session.Snapshot.Get<LocalClient110WorkshopReplay>();
                bool currentReplay = context.NativeRequestIsNew is null && previous is not null
                    && previous.Revision == before.Revision
                    && previous.AccountRevision == before.AccountRevision && previous.CharacterId == before.CharacterId;
                if (recipe)
                {
                    var req = Client110RecipeEnchantPackets.ReadRecipe(packet.Body);
                    if (currentReplay && previous!.Request is LocalClient110RecipeCommand old
                        && old.Sequence == packet.Sequence && old.Slot == req.Slot && old.Count == req.Count)
                        return await Reject("Recipe request already committed");
                    var source = Find(0, req.Slot);
                    var definition = await Task.Run(() => catalog.ReadRecipe(source.Template.TemplateId), token);
                    command = new LocalClient110RecipeCommand(packet.Sequence, req.Slot, req.Count, source, definition,
                        (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 999999999));
                }
                else
                {
                    var req = Client110RecipeEnchantPackets.ReadPortableEnchant(packet.Body);
                    if (currentReplay && previous!.Request is LocalClient110PortableEnchantCommand old
                        && old.Sequence == packet.Sequence && old.Card.Slot == req.CardSlot && old.Device.Slot == req.DeviceSlot
                        && old.Target.Location == req.TargetList && old.Target.Slot == req.TargetSlot)
                        return await Reject("Portable enchant request already committed");
                    var card = Find(0, req.CardSlot);
                    var target = Find(req.TargetList, req.TargetSlot);
                    var device = Find(0, req.DeviceSlot);
                    var rule = await Task.Run(() => catalog.ReadPortableEnchant(device.Template.TemplateId,
                        card.Template.TemplateId, target.Template.TemplateId), token);
                    command = new LocalClient110PortableEnchantCommand(packet.Sequence, card, target, device, rule.Enchant, rule.Equipment);
                }
            }
            catch (Exception ex) when (ex is ProtocolException or InvalidDataException or IOException or FormatException or OverflowException)
            {
                return await Reject(ex.Message);
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalClient110WorkshopOutcome
                ?? throw new ProtocolException("110CN recipe or enchant owner omitted its result");
            if (outcome.Status == "LeaseLost") throw new ProtocolException("110CN recipe or enchant owner is retired");
            if (outcome.Status != "Used" || outcome.Assets is not { } saved)
                return await Reject(outcome.Reason);

            if (recipe)
            {
                var existing = LocalItemRules.All(before!).Where(row => row.Template.TemplateId == outcome.ProductId)
                    .ToDictionary(row => row.InstanceId, row => row.Count);
                var products = LocalItemRules.All(saved).Where(row => row.Location == 0
                        && row.Template.TemplateId == outcome.ProductId && row.Count > existing.GetValueOrDefault(row.InstanceId))
                    .Select(row => LocalAssetsModule.ItemView(row)).ToArray();
                // ACK25 applies its debit list on the client. The absolute inventory then reconciles the final counts.
                await Reply(Client110RecipeEnchantPackets.RecipeSucceeded(
                    outcome.Debits.Select(row => (row.Expected!.Slot, row.Count)).ToArray(), products));
                await Client110FestivalItemsModule.SendOrdinaryBag188Async(context, packet.Sequence, saved, token);
            }
            else
            {
                await Client110FestivalItemsModule.SendOrdinaryBag188Async(context, packet.Sequence, saved, token);
                if (command is LocalClient110PortableEnchantCommand { Target.Location: 3 }
                    && outcome.Account.Selected is { } character)
                {
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, character, saved, token);
                    var actor = LocalEntryModule.View(character);
                    await Client110FestivalItemsModule.SendNoticeAsync(context, 2, packet.Sequence,
                        LocalActorProjection.Mode1(context, actor, true, saved), token);
                    uint fame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, saved);
                    await Client110FestivalItemsModule.SendNoticeAsync(context, Client110EntryPackets.FameUpdateNoticeOpcode,
                        packet.Sequence, Client110EntryPackets.FameUpdate(character.Id, fame), token);
                }
                await Reply(Client110RecipeEnchantPackets.PortableEnchantSucceeded());
                await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                    context, packet.Sequence, quests, LocalQuestsRules.IsClient110EnchantQuest, token, unlockSpecialChannelQuests);
            }
            return new("Client110RecipeEnchantUsed");
        }
    }
}
