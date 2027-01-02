using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Standalone native 110CN solo dungeon route adapter (M4 + Wave5 M8):
/// selector/entry/load/move-room (C15/C16/C37/C45), delegated combat &amp; drops (C39/C43),
/// player death/revival/town return (C40/C41/C42/C132), settlement/cards/exit (C117/C46/C69/C70/C71/C72/C1426),
/// durability/repair/HP-MP recovery/silent action (C48/C23/C897/C38), Abaddon tower mechanics (C1701/C1702/C1703),
/// special reward counters/announcements (N1734/N537/N12+4B), checkpoint recovery (SendRecoveredEntryAsync),
/// serialized scene control (C191), and 110CN town recovery confirmation wrapper on C35.
/// All game state mutations continue to be owned exclusively by <see cref="GameSession"/>.
/// </summary>
public static partial class Client110DungeonModule
{
    private static readonly ushort[] OwnedOpcodes =
    [
        15, 16, 37, 45, LocalDungeonPackets.OperationHopeSelectOpcode, Client110DungeonPackets.AssaultModeSelectOpcode,
        39, 43,
        40, 41, 42, 132,
        117, 46, 69, 70, 71, 72, 1426,
        23, 38, 48, 897,
        1701, 1702, 1703
    ];

    private static readonly byte[] AutomaticRepairBody7 = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0x00];
    private static readonly byte[] AutomaticRepairBody8 = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0x00, 0x00];

    internal static IReadOnlyList<ushort> EntryReplacedOpcodes => [15, 16, 37, 45, LocalDungeonPackets.OperationHopeSelectOpcode];

    internal static IFrameHandler WrapTownRecovery(IFrameHandler inner, ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests = false)
        => LocalSessionProjectionGate.Serialize(new TownRecoveryHandler(inner, quests, unlockSpecialChannelQuests));

    internal static IFrameHandler WrapSpecialRewardEntry(IFrameHandler inner)
        => LocalSessionProjectionGate.Serialize(new SpecialRewardEntryWrapper(inner));

    internal static ValueTask ProjectSpecialRewardEntryAsync(
        WirePacket packet,
        RouteContext context,
        RouteResult result,
        CancellationToken token)
    {
        int specialChannelId = context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby } ch
            ? ch.SpecialChannelId
            : context.ChannelId;
        if (result.Outcome is "LocalEntrySelected" or "LocalEntryTownLoading" or "LocalEntryTownEntered" or "LocalEntryTownReady"
            or "LocalEntryOculusLoading" or "LocalEntryOculusEntered" or "LocalEntryOculusReady"
            || (specialChannelId is 72 or 73 or Client110NoblesseCodeModule.ChannelId or Client110AdvancedDungeonModule.CodeNameGaeBolgChannelId
                && result.Outcome is "LocalEntrySpecialLobbyLoading" or "LocalEntrySpecialLobbyEntered" or "LocalEntrySpecialLobbyReady"))
            return ProjectSpecialRewards110Async(context, packet.Sequence, token);
        return ValueTask.CompletedTask;
    }

    internal static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> CommandRoutes(
        ILocalQuestCatalog? quests = null,
        Serve100.Infrastructure.Resources.Client110MonsterCollectionResourceLoader? monsterCollection = null,
        ILocalTownRoutes? towns = null)
    {
        IFrameHandler flow = LocalSessionProjectionGate.Serialize(new DungeonFlowHandler(quests));
        foreach (ushort op in new ushort[] { 15, 16, 37, 45, LocalDungeonPackets.OperationHopeSelectOpcode })
            yield return Route(op, flow);
        yield return Route(Client110DungeonPackets.AssaultModeSelectOpcode,
            LocalSessionProjectionGate.Serialize(new AssaultModeSelectHandler()));

        yield return Route(39, LocalSessionProjectionGate.Serialize(new CombatHandler(quests, monsterCollection)));
        yield return Route(43, LocalSessionProjectionGate.Serialize(new PickupHandler()));

        IFrameHandler revival = LocalSessionProjectionGate.Serialize(new RevivalHandler(towns));
        foreach (ushort op in new ushort[] { 40, 41, 42, 132 })
            yield return Route(op, revival);

        IFrameHandler settlement = LocalSessionProjectionGate.Serialize(new SettlementHandler());
        foreach (ushort op in new ushort[] { 117, 46, 69, 70, 71, 72, 1426 })
            yield return Route(op, settlement);

        yield return Route(48, LocalSessionProjectionGate.Serialize(new DurabilityHandler()));
        yield return Route(23, LocalSessionProjectionGate.Serialize(new RepairHandler()));
        yield return Route(897, LocalSessionProjectionGate.Serialize(new HpMpRecoveryHandler()));
        yield return Route(38, LocalSessionProjectionGate.Serialize(new SilentCombatActionHandler()));

        IFrameHandler abaddon = LocalSessionProjectionGate.Serialize(new AbaddonMechanicsHandler());
        foreach (ushort op in new ushort[] { 1701, 1702, 1703 })
            yield return Route(op, abaddon);
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        ILocalQuestCatalog? quests = null,
        ILocalTownRoutes? towns = null)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);

        var owned = new HashSet<ushort>(OwnedOpcodes);
        foreach (var route in entryRoutes)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            {
                if (owned.Contains(route.Key.Opcode))
                    continue;
                if (route.Key.Opcode is 35 or 623 or 36 or 1418)
                {
                    yield return new(route.Key, WrapTownRecovery(route.Value, quests));
                    continue;
                }
                if (route.Key.Opcode == 191)
                {
                    yield return new(route.Key, LocalSessionProjectionGate.Serialize(route.Value));
                    continue;
                }
                if (route.Key.Opcode is 4 or 120 or 143)
                {
                    yield return new(route.Key, WrapSpecialRewardEntry(route.Value));
                    continue;
                }
            }
            yield return route;
        }

        foreach (var route in CommandRoutes(quests, towns: towns))
            yield return route;
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    internal static ValueTask SendReplyAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    internal static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    internal static RouteContext WithBridgeFlag(RouteContext context)
        => context.Client110Bridge ? context : context with { Client110Bridge = true };

    // -------------------------------------------------------------------------
    // 110CN Projection Builders (188B N13/N14, N28/N29 WireRun, N561/N342)
    // -------------------------------------------------------------------------

    private static byte WisdomHellType(LocalDungeonDefinition definition) => definition.WisdomReward?.Pool switch
    {
        3 => 6,
        2 => 3,
        _ => 0
    };

    // 均衡仲裁者 (100003305) 天平光效等级（DNF.exe 0x140861210/0x140861290 实证）：
    // 0 -> R 普通（无基础史诗），3 -> SR 金光（必出 1 件史诗），6 -> SSR 彩光（天平蓄满 / 双黄含自定义 / 单自定义+高价值大奖）。
    // 与 LocalClient110EpicDropCatalog.RollArbitratorPillar 共享 LocalArbitratorGaugeRules.PlanPillarOutcome，保证光效与出货 100% 一致。
    internal static byte ArbitratorHellGrade(uint seed, bool arbitratorPity = false)
        => LocalArbitratorGaugeRules.HellGrade(seed, arbitratorPity);

    private static LocalDungeonWirePassiveItem[] PassiveRoomItems(LocalDungeonState run, LocalDungeonRoom room, bool create)
        => !create || room.GrandineStones.IsDefaultOrEmpty ? [] :
            LocalDungeonCombatRules.GrandineRoomItems(run, room)
                .Select(p => new LocalDungeonWirePassiveItem(p.Association, p.Slot, p.Item)).ToArray();

    private static LocalDungeonWireMonster[] RoomMonsters110(LocalDungeonRoom room)
        => room.Monsters.Where(m => !m.WatcherIntruder)
            .Select(m => new LocalDungeonWireMonster(m.Code, m.Level, m.Type)
            {
                AiScriptIndex = m.AiScriptIndex,
                NativeSpawnIndex = m.NativeSpawnIndex,
                SpecialPassiveObjectIndex = m.SpecialPassiveObjectIndex,
                HellPhase = m.HellPhase, ClassicHellApc = m.ClassicHellApc
            }).ToArray();

    internal static LocalDungeonWireRun BuildEntryWireRun(LocalDungeonState run, LocalCharacter? selected = null)
    {
        var definition = run.Definition ?? throw new ProtocolException("110CN dungeon entry lacks a committed definition");
        var room = run.Room ?? definition.Start;
        bool arbitratorPity = selected is not null && LocalArbitratorGaugeRules.IsFull(selected.Gameplay);
        return new LocalDungeonWireRun(
            definition.Id,
            definition.MazeIndex,
            definition.BossX,
            definition.BossY,
            room.X,
            room.Y,
            room.MapId,
            run.Seed,
            RoomMonsters110(room),
            LocalDungeonNavigation.ActorBase(run),
            CreateRoom: true)
        {
            PassiveItems = PassiveRoomItems(run, room, true),
            ExtraItems = LostLandExtraItems(run, room.X, room.Y),
            Companions = room.Companions.Select(c => new LocalDungeonWireCompanion(c.Code, c.Level, c.Type, c.ScriptIndex)).ToArray(),
            Difficulty = definition.Difficulty,
            ChallengeStage = definition.ChallengeStage,
            Wisdom = definition.Id == LocalWisdomRules.Dungeon,
            HellX = definition.HellRoomX ?? (byte)0xFF,
            HellY = definition.HellRoomY ?? (byte)0xFF,
            ClassicHellX = definition.ClassicHell?.X,
            ClassicHellY = definition.ClassicHell?.Y,
            HellType = definition.HellRoomType != 0
                ? definition.HellRoomType
                : definition.Id == LocalDungeonCombatRules.ArbitratorDungeonId
                    ? ArbitratorHellGrade(run.Seed, arbitratorPity)
                    : definition.ClassicHell?.HellType ?? WisdomHellType(definition),
            HellPartyFlag = definition.ActiveHarlemHellMode != LocalHarlemHellRules.ModeNone
        };
    }

    internal static LocalDungeonWireRun BuildRoomWireRun(LocalDungeonState run, bool? createRoomOverride = null)
    {
        var definition = run.Definition ?? throw new ProtocolException("110CN room transition lacks a committed definition");
        var next = run.Scene ?? throw new ProtocolException("110CN room transition lacks a committed scene");
        bool createRoom = createRoomOverride ?? run.CreateCurrentRoom;
        return new LocalDungeonWireRun(
            definition.Id,
            definition.MazeIndex,
            definition.BossX,
            definition.BossY,
            next.X,
            next.Y,
            next.MapId,
            run.Seed,
            RoomMonsters110(next),
            LocalDungeonNavigation.SceneActorBase(run),
            createRoom)
        {
            PassiveItems = PassiveRoomItems(run, next, createRoomOverride ?? run.CreateCurrentRoom),
            ExtraItems = createRoom ? LostLandExtraItems(run, next.X, next.Y) : [],
            Companions = next.Companions.Select(c => new LocalDungeonWireCompanion(c.Code, c.Level, c.Type, c.ScriptIndex)).ToArray(),
            TransitionMode = run.TransitionMode,
            ClassicHellX = definition.ClassicHell?.X,
            ClassicHellY = definition.ClassicHell?.Y,
            HellType = definition.ClassicHell?.HellType ?? 0,
            HellPartyFlag = definition.ActiveHarlemHellMode != LocalHarlemHellRules.ModeNone
        };
    }

    private static LocalDungeonWireExtraItem[] LostLandExtraItems(LocalDungeonState run, byte x, byte y)
        => run.GroundDrops.Values
            .Where(drop => drop.RoomX == x && drop.RoomY == y && LocalLostLandObjectDrops.IsBoxDrop(drop) && drop.Reward.Template is not null)
            .OrderBy(drop => drop.DeathKey, StringComparer.Ordinal)
            .ThenBy(drop => drop.SceneSlot)
            .Select(drop => new LocalDungeonWireExtraItem(
                LocalLostLandObjectDrops.ObjectIndex(drop),
                // 90CN 把这条附加行的 GlobalSequence 写成客户端会原样带回 C43 的小号。
                // 110CN FindObjectByKey 要求该字段高 16 位为 0，与 N38 一样用本局场景槽。
                drop.SceneSlot,
                drop.Reward.Template!.TemplateId,
                drop.Reward.StackCount))
            .ToArray();

    private static LocalAssetsSnapshot? ResolveEntryAssets(LocalDungeonOutcome outcome, RouteContext context)
    {
        if (outcome.Assets is { } entryAssets)
            return entryAssets;
        var snapshot = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        return snapshot?.BelongsTo(outcome.Account) == true ? snapshot : null;
    }

    private static LocalBagItemView[] BuildWornViews(LocalAssetsSnapshot assets)
        => assets.Worn.Select(LocalAssetsModule.ItemView).ToArray();

    internal static byte[] BuildBagN13(LocalAssetsSnapshot assets)
        => Client110AssetsPackets.OrdinaryBag(
            checked((uint)assets.Gold),
            checked((uint)assets.Coin),
            LocalItemRules.All(assets).Where(row => row.Location == 0).Select(LocalAssetsModule.ItemView).ToArray(),
            assets.BagExpansion);

    internal static byte[] BuildBagUpdateN14(
        uint? gold,
        IReadOnlyList<LocalBagItemView> updates,
        IReadOnlyList<ushort>? deletedSlots = null,
        uint? coin = null)
    {
        if (gold is null && coin is null)
            return Client110AssetsPackets.OrdinaryBagDelta(0, updates, deletedSlots);

        IReadOnlyList<ushort> cleared = deletedSlots ?? [];
        if (updates.Any(x => x is null || x.Slot is < 3 or > 374)
            || cleared.Any(s => s is < 3 or > 374)
            || updates.Select(x => x.Slot).Distinct().Count() != updates.Count
            || cleared.Distinct().Count() != cleared.Count
            || updates.Any(x => cleared.Contains(x.Slot)))
        {
            throw new ProtocolException("110CN ordinary bag update contains invalid or overlapping slots");
        }

        int totalCount = (gold.HasValue ? 1 : 0) + (coin.HasValue ? 1 : 0) + updates.Count + cleared.Count;
        var writer = new PacketWriter(3 + totalCount * Client110AssetsPackets.ItemRowBytes)
            .U8(0)
            .U16(checked((ushort)totalCount));
        if (gold is { } goldAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(0, 0, Math.Min(goldAmount, (uint)int.MaxValue)));
        if (coin is { } coinAmount)
            writer.Raw(Client110AssetsPackets.WalletRow(1, 1, coinAmount));
        foreach (var item in updates.OrderBy(x => x.Slot))
            writer.Raw(Client110AssetsPackets.ItemRow(item));
        foreach (ushort slot in cleared.Order())
            writer.Raw(Client110AssetsPackets.EmptyDeleteRow(slot));
        return writer.Bytes();
    }

    internal static IReadOnlyList<byte[]> BuildBagDeltaN14(
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,
        bool refreshWallets = false)
    {
        var old = LocalItemRules.All(before).Where(row => row.Location == 0).ToDictionary(row => row.Slot);
        var current = LocalItemRules.All(after).Where(row => row.Location == 0).ToDictionary(row => row.Slot);
        var changed = current.Values
            .Where(row => !old.TryGetValue(row.Slot, out var prior) || !LocalItemRules.Same(prior, row))
            .ToArray();
        var replaced = changed
            .Where(row => old.TryGetValue(row.Slot, out var prior)
                && (prior.InstanceId != row.InstanceId || prior.Template.TemplateId != row.Template.TemplateId))
            .Select(row => row.Slot)
            .ToArray();

        var bodies = new List<byte[]>();
        if (replaced.Length != 0)
            bodies.Add(Client110AssetsPackets.OrdinaryBagDelta(0, [], replaced));

        var removed = old.Keys.Except(current.Keys).ToArray();
        uint? gold = refreshWallets || before.Gold != after.Gold ? checked((uint)after.Gold) : null;
        uint? coin = refreshWallets || before.Coin != after.Coin ? checked((uint)after.Coin) : null;
        if (gold.HasValue || coin.HasValue || changed.Length != 0 || removed.Length != 0)
            bodies.Add(BuildBagUpdateN14(gold, changed.Select(LocalAssetsModule.ItemView).ToArray(), removed, coin));

        return bodies;
    }

    internal static byte[] BuildActiveQuestsN561(
        LocalCharacter character,
        LocalAssetsSnapshot assets,
        ILocalQuestCatalog quests,
        bool inDungeon)
    {
        var active = character.Gameplay.Quests.Active.OrderBy(row => row.Key).ToArray();
        var entries = new List<(ushort QuestId, uint Remaining)>(active.Length);
        foreach (var row in active)
        {
            if(LocalQuestNpcProjection.SuppressedQuests(character).Contains(row.Key))continue;
            if (row.Key == 0 || row.Key >= Client110QuestPackets.MaxClearedQuestId)
                continue;
            if (quests.Get(row.Key) is not { } definition)
                continue;
            uint remaining = row.Value.Remaining.IsDefaultOrEmpty ? 0u : row.Value.Remaining[0];
            try
            {
                remaining = LocalQuestsRules.Remaining(character, assets, definition, quests, inDungeon);
            }
            catch (InvalidDataException)
            {
                // Cross-version PVF upgrade tolerance: fall back to persisted remaining counter.
            }
            entries.Add((row.Key, remaining));
        }
        return Client110QuestPackets.ActiveQuests(entries);
    }

    internal static byte[] BuildClearedQuestsN342(LocalCharacter character, bool unlockSpecialChannelQuests = false,
        ILocalQuestCatalog? quests = null)
        => Client110QuestPackets.ClearedQuests(
            Client110QuestsCommerceModule.BuildClearedQuestIds(character, unlockSpecialChannelQuests, quests));

}
