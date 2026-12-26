using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110FestivalItemsModule
{
    // ======================== 公共 188B / 110CN 投影辅助 ========================

    private static async ValueTask SendCraftAckAndDelta188Async(
        RouteContext context,
        ushort opcode,
        ushort sequence,
        LocalEquipmentCraftCommand command,
        LocalEquipmentCraftOutcome outcome,
        byte[] ackBody,
        CancellationToken token)
    {
        var assets = outcome.Assets!;
        byte[] bagDelta188;
        if (outcome.BeforeAssets is { } before)
        {
            var oldRows = LocalItemRules.All(before)
                .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
                .ToDictionary(row => row.Slot, row => Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
            var currentRows = LocalItemRules.All(assets)
                .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
                .ToDictionary(row => row.Slot);
            var changes = currentRows.Values
                .Select(LocalAssetsModule.ItemView)
                .Where(row => !oldRows.TryGetValue(row.Slot, out var old)
                    || !old.AsSpan().SequenceEqual(Client110AssetsPackets.ItemRow(row)))
                .ToArray();
            var cleared = oldRows.Keys.Except(currentRows.Keys).ToArray();
            bagDelta188 = Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(
                ClampGoldU32(assets.Gold), changes, cleared);
        }
        else
        {
            bagDelta188 = Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(
                ClampGoldU32(assets.Gold), BuildBagViews(assets, 0));
        }

        byte[]? wornDelta188 = null;
        byte[]? actorMode1 = null;
        byte[]? actorMode0 = null;
        LocalCharacter? wornCharacter = null;
        if (command.List == 3 && outcome.Account.Selected is { } character)
        {
            wornCharacter = character;
            var wornTarget = assets.Worn.SingleOrDefault(row => row.Slot == command.Slot);
            wornDelta188 = Client110FestivalItemsPackets.OrdinaryWornSlotDelta188(
                command.Slot, wornTarget is null ? null : LocalAssetsModule.ItemView(wornTarget));
            var view = LocalEntryModule.View(character);
            actorMode1 = LocalActorProjection.Mode1(context, view, true);
            if (command.Slot == 12)
                actorMode0 = LocalActorProjection.Mode0(context, view);
        }

        await SendAckAsync(context, opcode, sequence, ackBody, token);
        await SendNoticeAsync(context, 14, sequence, bagDelta188, token);
        if (actorMode1 is not null)
        {
            await SendNoticeAsync(context, 2, sequence, actorMode1, token);
            await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, sequence, wornCharacter!, assets, token);
        }
        else if (wornDelta188 is not null)
        {
            await SendNoticeAsync(context, 14, sequence, wornDelta188, token);
        }
        if (actorMode0 is not null)
            await SendNoticeAsync(context, 2, sequence, actorMode0, token);
    }

    private static List<byte[]> BuildCollectBoxProjectionPackets(
        LocalAccountSnapshot account,
        LocalCharacter character,
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        DateTimeOffset now)
    {
        var packets = new List<byte[]>();
        byte selected = character.Gameplay.CollectBox?.Selected ?? 0;

        if (collectBoxes is { Boxes.Count: > 0 })
        {
            byte active = collectBoxes.Boxes.Any(b => (b.Enabled || catalog.IsCollectBoxEnabled(b.Index)) && b.Index == selected)
                ? selected
                : (byte)0;
            foreach (var box in collectBoxes.Boxes.OrderBy(b => b.Index == active))
            {
                bool enabled = box.Enabled || catalog.IsCollectBoxEnabled(box.Index);
                var visible = LocalCollectBoxRules.Visible(account, box, now);
                packets.Add(LocalCollectBoxPackets.State(
                    box.Index,
                    enabled && active == box.Index,
                    0,
                    enabled,
                    visible.Select(b => b.Item.Template.TemplateId).ToArray()));
            }
            if (active == 0)
                packets.Add(LocalCollectBoxPackets.State(0, true, 0, false, []));
            return packets;
        }

        var state = character.Gameplay.CollectBox;
        var boxIds = new SortedSet<byte>();
        if (!catalog.CollectBoxIds.IsDefaultOrEmpty)
        {
            foreach (byte id in catalog.CollectBoxIds)
                boxIds.Add(id);
        }
        if (state is not null)
        {
            if (state.Selected != 0)
                boxIds.Add(state.Selected);
            foreach (var bead in state.Beads)
                boxIds.Add(bead.Box);
        }

        if (boxIds.Count == 0)
            return packets;

        bool fallbackPermissive = catalog.CollectBoxIds.IsDefaultOrEmpty;
        byte activeFallback = selected != 0 && (fallbackPermissive || catalog.IsCollectBoxEnabled(selected))
            ? selected
            : (byte)0;

        foreach (byte boxId in boxIds.OrderBy(id => id == activeFallback))
        {
            packets.Add(BuildSingleCollectBoxPacket(account, character, boxId, activeFallback, catalog, collectBoxes: null, now));
        }
        if (activeFallback == 0)
            packets.Add(LocalCollectBoxPackets.State(0, true, 0, false, []));
        return packets;
    }

    private static byte[] BuildSingleCollectBoxPacket(
        LocalAccountSnapshot account,
        LocalCharacter character,
        byte boxId,
        byte selectedBox,
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        DateTimeOffset now)
    {
        var defined = collectBoxes?.Boxes.SingleOrDefault(b => b.Index == boxId);
        var (enabled, items) = ResolveCollectBox(account, character, boxId, catalog, defined, now);
        return LocalCollectBoxPackets.State(boxId, enabled && selectedBox == boxId, 0, enabled, items);
    }

    internal static LocalActiveCollectBoxView? ActiveCollectBox(
        LocalAccountSnapshot account, Client110FestivalCatalog catalog, ILocalCollectBoxes? collectBoxes, DateTimeOffset now)
    {
        if (account.Selected is not { } character || character.Gameplay.CollectBox is not { Selected: > 0 } state)
            return null;
        var defined = collectBoxes?.Boxes.SingleOrDefault(b => b.Index == state.Selected);
        if (defined is null && collectBoxes is { Boxes.Count: > 0 })
            return null;
        var (enabled, items) = ResolveCollectBox(account, character, state.Selected, catalog, defined, now);
        return enabled ? new LocalActiveCollectBoxView(state.Selected, items) : null;
    }

    private static (bool Enabled, uint[] Items) ResolveCollectBox(
        LocalAccountSnapshot account, LocalCharacter character, byte boxId, Client110FestivalCatalog catalog,
        LocalCollectBoxDefinition? defined, DateTimeOffset now)
    {
        if (defined is not null)
        {
            bool enabled = defined.Enabled || catalog.IsCollectBoxEnabled(boxId);
            var visible = LocalCollectBoxRules.Visible(account, defined, now);
            return (enabled, visible.Select(b => b.Item.Template.TemplateId).ToArray());
        }

        bool permanent = catalog.CollectBoxIds.IsDefaultOrEmpty ? boxId != 0 : catalog.IsCollectBoxEnabled(boxId);
        IEnumerable<LocalCharacter> owners = permanent ? account.Characters : [character];
        uint[] itemIds = owners
            .SelectMany(c => (c.Gameplay.CollectBox ?? LocalCollectBoxState.Empty).Beads)
            .Where(b => b.Box == boxId && (!permanent || IsBeadActive(b.Item, now)))
            .DistinctBy(b => b.Position)
            .OrderBy(b => b.Position)
            .Select(b => b.Item.Template.TemplateId)
            .ToArray();
        return (permanent, itemIds);
    }

    private static bool IsBeadActive(LocalItemAsset item, DateTimeOffset now)
        => !LocalFixedExpirationPolicy.IsExpired(item, now.ToUnixTimeSeconds());

    internal static void AddQuests110(
        List<(byte Class, ushort Opcode, byte[] Body)> bodies,
        LocalCharacter character,
        LocalAssetsSnapshot? assets = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false,
        Func<uint,LocalQuestTicketDefinition?>? findPreparedTicket = null)
    {
        var activeRows = character.Gameplay.Quests.Active
            .Where(kvp => kvp.Key > 0 && kvp.Key < Client110QuestPackets.MaxClearedQuestId)
            .OrderBy(kvp => kvp.Key)
            .Select(kvp => (kvp.Key, kvp.Value.Remaining.IsDefaultOrEmpty ? 0u : kvp.Value.Remaining[0]))
            .ToArray();
        bodies.Add((0, Client110QuestPackets.ActiveQuestsOpcode, Client110QuestPackets.ActiveQuests(activeRows)));

        if (quests is not null && character.Level > 0 && character.Gameplay.Initialized)
        {
            var available = Client110QuestsCommerceModule.BuildAvailableQuestIds(character, quests, assets, findPreparedTicket);
            bodies.Add((0, Client110QuestPackets.AvailableQuestsOpcode, Client110QuestPackets.AvailableQuests(character.Level, available)));
        }

        var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests, quests);
        bodies.Add((0, Client110QuestPackets.ClearedQuestsOpcode, Client110QuestPackets.ClearedQuests(cleared)));
    }

    internal static LocalBagItemView[] BuildBagViews(LocalAssetsSnapshot assets, byte location)
        => LocalItemRules.All(assets)
            .Where(row => row.Location == location && (location != 0 || row.Slot is >= 3 and <= 374))
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();

    internal static byte[] OrdinaryBagPacket188(LocalAssetsSnapshot assets)
    {
        ushort expansion = assets.BagExpansion is 0 or 8 or 16 or 24 ? assets.BagExpansion : (ushort)0;
        return Client110AssetsPackets.OrdinaryBag(
            ClampGoldU32(assets.Gold),
            ClampU32(assets.Coin),
            BuildBagViews(assets, 0),
            expansion);
    }

    internal static byte[] ConsumableSlotDelta188(LocalAssetsSnapshot assets, ushort slot)
    {
        var row = LocalItemRules.All(assets).SingleOrDefault(item => item.Location == 0 && item.Slot == slot);
        return SingleSlotDelta188(slot, row);
    }

    internal static byte[] SingleSlotDelta188(ushort slot, LocalItemAsset? row)
        => row is null
            ? Client110AssetsPackets.OrdinaryBagDelta(0, [], [slot])
            : Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(row)]);

    internal static byte[] AvatarBagPacket188(LocalCharacter character)
    {
        var state = character.Gameplay.SpecialAssets;
        var items = state.Items.Where(r => r.Location == 1 && r.Avatar is not null)
            .Select(LocalSpecialAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.AvatarBag188(items, state.AvatarExpansion);
    }

    internal static byte[] AvatarWornPacket188(LocalCharacter character)
    {
        var items = character.Gameplay.SpecialAssets.Items
            .Where(r => r.Location == 3 && r.Avatar is not null)
            .Select(LocalSpecialAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.AvatarWorn188(items);
    }

    internal static byte[] PetBagPacket188(LocalCharacter character, LocalAssetsSnapshot assets)
    {
        var pets = character.Gameplay.SpecialAssets.Items
            .Where(r => r.Location == 7)
            .Select(LocalSpecialAssetsModule.ItemView)
            .ToArray();
        var supplies = assets.Items
            .Where(r => r.Location == 7 && r.Template.PetConsumable)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.PetBag188(pets, supplies);
    }

    internal static byte[] PetWornPacket188(LocalCharacter character)
    {
        var rows = character.Gameplay.SpecialAssets.Items;
        var pet = rows.SingleOrDefault(r => r.Location == 3 && r.Slot == 26 && r.Pet is not null);
        var skin = rows.SingleOrDefault(r => r.Location == 3 && r.Slot == 33 && r.Pet is not null);
        return Client110FestivalItemsPackets.PetWorn188(
            pet is null ? null : LocalSpecialAssetsModule.ItemView(pet),
            skin is null ? null : LocalSpecialAssetsModule.ItemView(skin),
            character.Gameplay.PetSkinUnlocked);
    }

    internal static byte[] RuneBagPacket188(LocalCharacter character)
    {
        var items = character.Gameplay.SpecialAssets.Items
            .Where(r => r.Location == 46 && r.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
            .Select(LocalSpecialAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.RuneBag46_188(items);
    }

    internal static byte[] RuneWornPacket188(LocalCharacter character)
    {
        var items = character.Gameplay.SpecialAssets.Items
            .Where(r => r.Location == 3 && r.Template.Kind == LocalSpecialItemKind.RuneTotem)
            .Select(LocalSpecialAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.RuneWorn188(items);
    }

    internal static byte[] CommonInventoryPacket188(LocalAssetsSnapshot assets)
    {
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == LocalItemRules.CommonInventoryLocation)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        return Client110FestivalItemsPackets.CommonInventory45_188(items);
    }

    internal static byte[] CreaturesPacket(LocalSpecialAssetsState state, ILocalPetNameCatalog? names)
        => LocalSpecialAssetsPackets.Creatures(
            state.Items.Where(r => r.Pet is not null)
                .Select(r => LocalSpecialAssetsModule.CreatureView(r, state.TownDisplay, names))
                .ToArray());

    internal static ValueTask SendOrdinaryBag188Async(
        RouteContext context, ushort sequence, LocalAssetsSnapshot assets, CancellationToken token)
        => SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence, OrdinaryBagPacket188(assets), token);

    internal static ValueTask SendCargo188Async(
        RouteContext context, ushort sequence, LocalAssetsSnapshot assets, byte list, CancellationToken token)
    {
        ushort capacity = list == 12 ? assets.AccountCargoCapacity : assets.PersonalCargoCapacity;
        uint gold = list == 12 ? ClampGoldU32(assets.AccountCargoGold) : 0u;
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == list && row.Slot < capacity)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence,
            Client110AssetsPackets.Cargo(list, capacity, items, gold), token);
    }

    internal static ValueTask SendAckAsync(
        RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    internal static ValueTask SendNoticeAsync(
        RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    internal static async ValueTask SendAllAsync(
        RouteContext context, ushort sequence, IReadOnlyList<(byte Class, ushort Opcode, byte[] Body)> bodies, CancellationToken token)
    {
        var frames = new byte[bodies.Count][];
        for (int i = 0; i < bodies.Count; i++)
        {
            var entry = bodies[i];
            frames[i] = PacketCodec.EncodeGame(PacketDirection.ServerToClient, entry.Class, entry.Opcode, sequence, entry.Body);
        }
        for (int i = 0; i < frames.Length; i++)
            await context.SendAsync(frames[i], token);
    }

    internal static uint ClampGoldU32(long gold) => (uint)Math.Clamp(gold, 0L, int.MaxValue);
    internal static uint ClampU32(long value) => (uint)Math.Clamp(value, 0L, uint.MaxValue);
}
