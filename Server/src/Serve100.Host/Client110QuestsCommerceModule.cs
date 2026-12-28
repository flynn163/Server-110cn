using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Host business adapter for M3: quest loop (C31..C34, N561/N342),
/// NPC shop buy/sell/repurchase (C21/C22/C310/N292), consumables/gift boxes/level tickets
/// (C30/C160/C410), and class change/replacement/scroll (C494/C777/C1880).
/// Self-contained with 188B N13 bag projection so it has no cross-module dependency on unmerged M2 adapters.
/// </summary>
public static class Client110QuestsCommerceModule
{
    internal static Func<byte, IEnumerable<uint>>? TownUnlockQuestIdsResolver;

    private static (uint Price, byte[] Row188)[] RepurchaseRows(RouteContext context, LocalAccountSnapshot account)
        => Client110RepurchaseLedger.Current(context.Session.Snapshot, account).Entries
            .Select(entry => (entry.Price, Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(entry.Sold))))
            .ToArray();

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        ILocalQuestCatalog quests)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);
        ArgumentNullException.ThrowIfNull(quests);

        var overrides = BuildCommandHandlers(quests);

        foreach (var route in entryRoutes)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: 120 or 143 })
            {
                yield return new(route.Key, new EntryProjectionHandler(route.Value, quests));
            }
            else if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 }
                && overrides.Remove(route.Key.Opcode, out var replacement))
            {
                yield return new(route.Key, replacement);
            }
            else
            {
                yield return route;
            }
        }

        foreach (var remaining in overrides)
            yield return new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, remaining.Key), remaining.Value);
    }

    internal static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(
        ILocalQuestCatalog quests,
        bool unlockSpecialChannelQuests = false,
        ILocalExpertJobCatalog? expertJobs = null,
        Client110DaphneShelf? daphne = null,
        Client110SeriaShelf? seria = null,
        ILocalCommerceCatalog? commerce = null)
    {
        var questHandler = new QuestHandler(quests, unlockSpecialChannelQuests, expertJobs);
        var pastQuestsHandler = new PastQuestsHandler(quests, unlockSpecialChannelQuests);
        var classHandler = new ClassChangeHandler(quests, unlockSpecialChannelQuests);
        return new Dictionary<ushort, IFrameHandler>
        {
            [31] = questHandler,
            [Client110QuestPackets.OpenHiddenQuestOpcode] = questHandler,
            [32] = questHandler,
            [33] = questHandler,
            [34] = questHandler,
            [1422] = pastQuestsHandler,
            [1449] = pastQuestsHandler,
            [Client110QuestPackets.QuestSkipByButtonOpcode] = new QuestSkipByButtonHandler(quests, unlockSpecialChannelQuests),
            [Client110CommercePackets.BuyOpcode] = new NpcBuyHandler(daphne, seria),
            [Client110CommercePackets.MaterialBuyOpcode] = new NpcMaterialBuy742Handler(),
            [Client110CommercePackets.TradingSystemOpcode] = new TradingSystemOpenHandler(commerce),
            [22] = new NpcSellHandler(),
            [Client110CommercePackets.RepurchaseOpcode] = new RepurchaseHandler(),
            [Client110CommercePackets.ExperienceBookOpcode] = new ExperienceBookHandler(quests, unlockSpecialChannelQuests),
            [Client110CommercePackets.BoxOpenOpcode] = new BoxOpenHandler(),
            [Client110CommercePackets.LevelTicketOpcode] = new LevelTicketHandler(quests, unlockSpecialChannelQuests),
            [Client110CommercePackets.ImageCommunicationUseOpcode] = new ImageCommunicationHandler(),
            [Client110CommercePackets.ClassChangeScrollOpcode] = classHandler,
            [LocalClassChangePackets.ReplacementOpcode] = classHandler,
            [LocalClassChangePackets.Opcode] = classHandler
        };
    }

    public static ValueTask ProjectQuestsAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        CancellationToken token,
        bool unlockSpecialChannelQuests = false)
        => ProjectQuestsInternalAsync(context, sequence, character, quests: null, assets: null, token, unlockSpecialChannelQuests);

    internal static uint[] BuildClearedQuestIds(
        LocalCharacter character,
        bool unlockSpecialChannelQuests = false,
        ILocalQuestCatalog? quests = null,
        LocalAccountSnapshot? account = null)
    {
        var ids = new HashSet<uint>();
        foreach (var row in character.Gameplay.Quests.Cleared)
        {
            if (row.Value != 0 && row.Key > 0 && row.Key < Client110QuestPackets.MaxClearedQuestId)
                ids.Add(row.Key);
        }
        if (account is not null)
        {
            foreach (ushort sharedId in LocalAccountQuestRules.CollectClearedIds(account, quests))
            {
                if (sharedId > 0 && sharedId < Client110QuestPackets.MaxClearedQuestId)
                    ids.Add(sharedId);
            }
        }

        if (unlockSpecialChannelQuests)
        {
            // unknownforest.cos still checks this removed activity entry quest.
            // Publish only its obsolete UI flag; never complete a current/active quest
            // or write synthetic progression to the character's saved state.
            if (character.Level >= 110 && quests is not null && quests.Get(21269) is null
                && !character.Gameplay.Quests.Active.ContainsKey(21269))
                ids.Add(21269u);

            foreach (uint unlockId in Client110QuestPackets.SpecialChannelUnlockQuestIds)
            {
                if (unlockId < Client110QuestPackets.MaxClearedQuestId
                    && CanProjectSpecialChannelQuest(character, unlockId, quests)
                    && !character.Gameplay.Quests.Active.ContainsKey((ushort)unlockId))
                {
                    ids.Add(unlockId);
                }
            }

            if (quests is not null && TownUnlockQuestIdsResolver is { } townResolver)
            {
                foreach (uint unlockId in townResolver(character.Level))
                {
                    if (unlockId == 0 || unlockId >= Client110QuestPackets.MaxClearedQuestId
                        || Array.IndexOf(Client110QuestPackets.SpecialChannelUnlockQuestIds, unlockId) >= 0
                        || character.Gameplay.Quests.Active.ContainsKey((ushort)unlockId))
                    {
                        continue;
                    }
                    // N342 is also the native C31 acceptance guard. A town permission is not
                    // quest completion: protect every current quest, including low-level and
                    // side quests. Only absent legacy flags may supplement the saved state.
                    // The explicit special-channel compatibility list above is independent.
                    if (quests.Get((ushort)unlockId) is not null
                        || Array.IndexOf(Client110QuestPackets.Client110MainlineEndpointQuestIds, unlockId) >= 0
                        || Array.IndexOf(Client110QuestPackets.ProtectedSpecialChannelQuestIds, unlockId) >= 0)
                        continue;
                    ids.Add(unlockId);
                }
            }
        }

        // 噩梦回廊（倒塌的记忆图书馆）DNF.exe 0x140435a26 硬编码校验的已下架前置任务 26533 (0x67a5)
        if (character.Level >= Serve100.Infrastructure.Resources.Client110NightmareTownRoutes.MinimumLevel
            && 26533u < Client110QuestPackets.MaxClearedQuestId
            && quests?.Get(26533) is null)
        {
            ids.Add(26533u);
        }

        // 国服每周任务系统（EventId=2548, etc/chn_weeklymissionsystem.etc）DNF.exe 0x141746003 硬校验的已下架前置任务 8734
        if (character.Level >= 96
            && 8734u < Client110QuestPackets.MaxClearedQuestId
            && quests?.Get(8734) is null)
        {
            ids.Add(8734u);
        }

        foreach(ushort suppressed in LocalQuestNpcProjection.SuppressedQuests(character))ids.Remove(suppressed);
        var result = ids.ToArray();
        Array.Sort(result);
        return result;
    }

    private static bool CanProjectSpecialChannelQuest(LocalCharacter character, uint questId, ILocalQuestCatalog? quests)
    {
        // N342 is also the native C31 acceptance guard (DNF.exe 0x3c5d405 -> 0x3c4abe0).
        // Never synthesize completion for any quest that exists in the current quest catalog;
        // players unlock channels by genuinely clearing their prerequisite quests.
        // Only removed/absent client-hardcoded gate flags (currently 21268 for ch87) may be projected.
        if (questId <= ushort.MaxValue && quests?.Get((ushort)questId) is not null)
            return false;
        int minimum = questId switch
        {
            21268 => 110,
            _ => int.MaxValue
        };
        return character.Level >= minimum;
    }

    internal static ushort[] BuildAvailableQuestIds(
        LocalCharacter character,
        ILocalQuestCatalog quests,
        LocalAssetsSnapshot? assets = null,
        Func<uint,LocalQuestTicketDefinition?>? findPreparedTicket = null,
        LocalAccountSnapshot? account = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(quests);

        if (!character.Gameplay.Initialized || character.Level == 0)
            return [];

        var state = character.Gameplay.Quests;
        var accountCleared = account is null
            ? ImmutableSortedSet<ushort>.Empty
            : LocalAccountQuestRules.CollectClearedIds(account, quests);
        var tickets = quests as ILocalQuestTicketCatalog;
        bool upper = character.Level >= 100 && tickets is not null && assets is not null
            && LocalQuestTicketRules.HasUsableUpperCoupon(assets);

        var ordinary = quests.ManualCandidates
            .Where(q => !q.HiddenFromNpc && !LocalQuestsRules.IsGrowthGuide(q)
                && !state.Active.ContainsKey(q.Id)
                && !accountCleared.Contains(q.Id)
                && LocalQuestsRules.AcceptanceIssue(character, q, quests, accountCleared) is null)
            .Select(q => q.Id);
        var slots = tickets is null ? [] : LocalQuestTicketRules.EquipmentSlotCandidates(character, tickets);
        var dpl = tickets is null || assets is null ? [] : LocalQuestTicketRules.DplCandidates(character, tickets, upper);
        var owned = tickets is null || assets is null || findPreparedTicket is null ? []
            : LocalQuestTicketRules.ItemCandidates(character,tickets,assets,findPreparedTicket);

        return ordinary
            .Concat(state.Active.Keys)
            .Concat(slots)
            .Concat(dpl)
            .Concat(owned)
            .Where(id => !accountCleared.Contains(id))
            .Where(id => !LocalQuestsRules.IsGrowthGuide(quests.Get(id)))
            .Where(id=>!LocalQuestNpcProjection.SuppressedQuests(character).Contains(id))
            .Where(id => id > 0 && id < Client110QuestPackets.MaxClearedQuestId)
            .Distinct()
            .Order()
            .ToArray();
    }

    internal static async ValueTask AdvanceClientActionQuestsAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        Func<LocalQuestDefinition, bool> predicate,
        CancellationToken token,
        bool unlockSpecialChannelQuests = false)
    {
        if (quests is null)
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || !LocalEntryRules.Owns(account, context.Session.Id))
            return;
        bool changed = false;
        foreach (var pair in character.Gameplay.Quests.Active)
        {
            var quest = quests.Get(pair.Key);
            if (quest is null || !predicate(quest))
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
            await ProjectQuestsInternalAsync(context, sequence, character, quests, null, token, unlockSpecialChannelQuests);
    }

    internal static async ValueTask ProjectQuestsInternalAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        ILocalQuestCatalog? quests,
        LocalAssetsSnapshot? assets,
        CancellationToken token,
        bool unlockSpecialChannelQuests = false,
        bool triggerGrowthGuideScan = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(character);

        assets ??= context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var accountCleared = account is null
            ? ImmutableSortedSet<ushort>.Empty
            : LocalAccountQuestRules.CollectClearedIds(account, quests);
        foreach (var (id, opened) in character.Gameplay.Quests.Active)
            if (!accountCleared.Contains(id) && LocalSeonHiddenQuestRules.MatchesSource(id, opened.ObjectiveHash))
                await SendNoticeAsync(context, Client110QuestPackets.OpenHiddenQuestNoticeOpcode, sequence,
                    Client110QuestPackets.HiddenQuestOpened(id), token);
        if(!LocalQuestNpcProjection.SuppressedQuests(character).IsEmpty)
            await SendNoticeAsync(context, Client110QuestPackets.ActiveQuestsOpcode, sequence,
                Client110QuestPackets.ActiveQuests([]), token);
        var growthGuideRows = await SendActiveQuestsAsync(context, sequence, character, quests, assets, token);
        await SendAvailableQuestsAsync(context, sequence, character, quests, assets, token);
        await SendClearedQuestsAsync(context, sequence, character, quests, token, unlockSpecialChannelQuests);
        if (triggerGrowthGuideScan && growthGuideRows.Length > 0)
        {
            await SendNoticeAsync(context, Client110QuestPackets.GrowthGuideAcceptNoticeOpcode, sequence,
                Client110QuestPackets.GrowthGuideAccepted(growthGuideRows), token);
        }
    }

    private static ValueTask SendAvailableQuestsAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        ILocalQuestCatalog? quests,
        LocalAssetsSnapshot? assets,
        CancellationToken token)
    {
        if (quests is null || character.Level == 0 || !character.Gameplay.Initialized)
            return ValueTask.CompletedTask;

        assets ??= context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var available = BuildAvailableQuestIds(character, quests, assets, context.PreparedQuestTicket, account);
        byte[] body = Client110QuestPackets.AvailableQuests(character.Level, available);
        return SendNoticeAsync(context, Client110QuestPackets.AvailableQuestsOpcode, sequence, body, token);
    }

    private static async ValueTask<(ushort QuestId, uint Remaining)[]> SendActiveQuestsAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        ILocalQuestCatalog? quests,
        LocalAssetsSnapshot? assets,
        CancellationToken token)
    {
        var (primaryRows, growthGuideRows) = BuildActiveQuestGroups(context, character, quests, assets);
        byte[] body = Client110QuestPackets.ActiveQuests(primaryRows, [], growthGuideRows);
        await SendNoticeAsync(context, Client110QuestPackets.ActiveQuestsOpcode, sequence, body, token);
        return growthGuideRows;
    }

    private static ValueTask SendClearedQuestsAsync(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        ILocalQuestCatalog? quests,
        CancellationToken token,
        bool unlockSpecialChannelQuests = false)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var cleared = BuildClearedQuestIds(character, unlockSpecialChannelQuests, quests, account);
        byte[] body = Client110QuestPackets.ClearedQuests(cleared);
        return SendNoticeAsync(context, Client110QuestPackets.ClearedQuestsOpcode, sequence, body, token);
    }

    private static ((ushort QuestId, uint Remaining)[] Primary, (ushort QuestId, uint Remaining)[] GrowthGuide) BuildActiveQuestGroups(
        RouteContext context,
        LocalCharacter character,
        ILocalQuestCatalog? quests,
        LocalAssetsSnapshot? assets)
    {
        var active = character.Gameplay.Quests.Active;
        if (active.IsEmpty)
            return ([], []);

        assets ??= context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var accountCleared = account is null
            ? ImmutableSortedSet<ushort>.Empty
            : LocalAccountQuestRules.CollectClearedIds(account, quests);
        bool inDungeon = context.Session.Snapshot.Get<LocalDungeonState>() is
        {
            Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
        };

        var primary = new List<(ushort QuestId, uint Remaining)>();
        var growthGuide = new List<(ushort QuestId, uint Remaining)>();
        foreach (var entry in active.OrderBy(kvp => kvp.Key))
        {
            if(accountCleared.Contains(entry.Key))continue;
            if(LocalQuestNpcProjection.SuppressedQuests(character).Contains(entry.Key))continue;
            if (entry.Key == 0 || entry.Key >= Client110QuestPackets.MaxClearedQuestId)
                continue;

            uint remaining = entry.Value.Remaining.IsDefaultOrEmpty ? 0u : entry.Value.Remaining[0];
            LocalQuestDefinition? definition = quests?.Get(entry.Key);
            if (definition is not null && assets is not null)
            {
                try
                {
                    remaining = LocalQuestsRules.Remaining(character, assets, definition, quests!, inDungeon);
                }
                catch (InvalidDataException)
                {
                    // Fall back to persisted active counter when catalog/asset projection is partial.
                }
            }
            if (LocalQuestsRules.IsGrowthGuide(definition))
                growthGuide.Add((entry.Key, remaining));
            else
                primary.Add((entry.Key, remaining));
        }
        return (primary.ToArray(), growthGuide.ToArray());
    }

    private static async ValueTask<(LocalCharacter Character, LocalAssetsSnapshot? Assets, bool Synced)> EnsureGrowthGuideSyncedAsync(
        RouteContext context,
        LocalCharacter character,
        LocalAssetsSnapshot? assets,
        ILocalQuestCatalog? quests,
        CancellationToken token)
    {
        if (quests is null)
            return (character, assets, false);
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        bool needsAccountSync = account is not null && LocalAccountQuestRules.NeedsSync(account, quests);
        if (!needsAccountSync && !LocalQuestsRules.NeedsGrowthGuideSync(character, quests))
            return (character, assets, false);
        var refreshed = await context.Session.SubmitAsync(new LocalDailyQuestRefreshCommand(), token);
        if (refreshed.Outcome is LocalGameplayOutcome { Result: LocalGameplayStatus.Initialized, Account.Selected: { } updated } outcome)
            return (updated, outcome.Assets ?? assets, true);
        return (character, assets, false);
    }

    private static LocalBagItemView[] BuildBagItems(LocalAssetsSnapshot assets)
        => LocalItemRules.All(assets)
            .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();

    private static LocalBagItemView[] BuildCargoItems(LocalAssetsSnapshot assets, byte list, ushort capacity)
        => LocalItemRules.All(assets)
            .Where(row => row.Location == list && row.Slot < capacity)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();

    private static ValueTask SendOrdinaryBagAsync(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot assets,
        CancellationToken token)
    {
        ushort expansion = assets.BagExpansion is 0 or 8 or 16 or 24 ? assets.BagExpansion : (ushort)0;
        byte[] body = Client110AssetsPackets.OrdinaryBag(
            ClampGoldU32(assets.Gold),
            ClampU32(assets.Coin),
            BuildBagItems(assets),
            expansion);
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, sequence, body, token);
    }

    private static ValueTask SendRepurchaseListAsync(
        RouteContext context,
        ushort sequence,
        IReadOnlyList<(uint Price, byte[] Row188)> entries,
        CancellationToken token)
        => SendNoticeAsync(context, Client110CommercePackets.RepurchaseListOpcode, sequence,
            Client110CommercePackets.RepurchaseList(entries), token);

    private static ValueTask SendAckAsync(
        RouteContext context,
        ushort opcode,
        ushort sequence,
        byte[] body,
        CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(
        RouteContext context,
        ushort opcode,
        ushort sequence,
        byte[] body,
        CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static uint ClampGoldU32(long gold) => (uint)Math.Clamp(gold, 0L, int.MaxValue);
    private static uint ClampU32(long value) => (uint)Math.Clamp(value, 0L, uint.MaxValue);

    internal static async ValueTask ProjectEntryAsync(
        WirePacket packet,
        RouteContext context,
        RouteResult result,
        ILocalQuestCatalog quests,
        CancellationToken token,
        bool unlockSpecialChannelQuests = false)
    {
        if (!context.Client110Bridge
            || result.Outcome is "LocalEntryAlreadyTownReady" or "LocalEntryTownSyncIgnored")
        {
            return;
        }

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var channelState = context.Session.Snapshot.Get<LocalChannelState>();
        bool inTown = account is
        {
            Phase: LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady,
            Selected: { Gameplay.Initialized: true }
        };
        bool inSpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, channelState);
        if ((!inTown && !inSpecialLobby)
            || account?.Selected is not { Gameplay.Initialized: true } character
            || !LocalEntryRules.Owns(account, context.Session.Id))
        {
            return;
        }

        if (account.Phase == LocalEntryPhase.TownReady
            && (LocalAccountQuestRules.NeedsSync(account, quests)
                || LocalQuestsRules.NeedsCrossVersionRebind(character, quests)
                || LocalQuestsRules.NeedsGrowthGuideSync(character, quests)))
        {
            var rebound = await context.Session.SubmitAsync(new LocalDailyQuestRefreshCommand(), token);
            if (rebound.Outcome is LocalGameplayOutcome { Result: LocalGameplayStatus.Initialized, Account: { Selected: { } updated } refreshed })
            {
                account = refreshed;
                character = updated;
            }
        }

        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        // On ready town entry, also push N2437 when growth guide quests are active so the client
        // runs 0x3c56160(0xe/0x20) and auto-reports C33 for client-evaluated items (insignia/talisman/buff-swap/custom/contract).
        await ProjectQuestsInternalAsync(context, packet.Sequence, character, quests, assets, token, unlockSpecialChannelQuests,
            triggerGrowthGuideScan: account.Phase == LocalEntryPhase.TownReady);
        var repurchaseEntries = RepurchaseRows(context, account);
        await SendRepurchaseListAsync(context, packet.Sequence, repurchaseEntries, token);
    }

    private sealed class EntryProjectionHandler(IFrameHandler inner, ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            await ProjectEntryAsync(packet, context, result, quests, token, unlockSpecialChannelQuests);
            return result;
        }
    }

    private sealed class QuestHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false, ILocalExpertJobCatalog? expertJobs = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var priorAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            byte? priorLevel = priorAccount?.Selected?.Level;
            byte priorSlotMask = priorAccount?.Selected is { } priorChar
                ? LocalEquipmentSlotRules.UnlockMask(priorChar.Gameplay.Quests)
                : (byte)0;
            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();

            SessionCommand command;
            bool isQuestionAnswer = false;
            bool openHidden = packet.Opcode == Client110QuestPackets.OpenHiddenQuestOpcode;
            uint hiddenId = 0;
            switch (packet.Opcode)
            {
                case Client110QuestPackets.OpenHiddenQuestOpcode:
                    hiddenId = Client110QuestPackets.ReadOpenHiddenQuest(packet.Body);
                    if (hiddenId > ushort.MaxValue || quests.Get((ushort)hiddenId) is not { } hiddenQuest
                        || !LocalSeonHiddenQuestRules.Supported(hiddenQuest))
                    {
                        await SendAckAsync(context, packet.Opcode, packet.Sequence,
                            Client110QuestPackets.OpenHiddenQuestAck(hiddenId, accepted: false), token);
                        return new("Client110QuestsRejected", "Hidden quest opening has no verified resource owner");
                    }
                    command = new LocalQuestAcceptCommand((ushort)hiddenId) { OpenHidden = true };
                    break;
                case 31:
                    command = new LocalQuestAcceptCommand(LocalQuestsPackets.ReadId(packet.Body, 31));
                    break;
                case 32:
                    command = new LocalQuestAbandonCommand(LocalQuestsPackets.ReadId(packet.Body, 32));
                    break;
                case 33:
                {
                    if (packet.Body.Length < 4
                        || BinaryPrimitives.ReadUInt16LittleEndian(packet.Body) != Client110QuestPackets.TriggerOpcode)
                    {
                        throw new ProtocolException("110CN quest trigger boundary mismatch");
                    }

                    ushort candidateId = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(2, 2));
                    bool looksLikeQuestion = quests.Get(candidateId)?.Kind == LocalQuestKind.Question
                        || (packet.Body.Length == Client110QuestPackets.QuestionAnswerBytes
                            && BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(4, 4)) == 0
                            && packet.Body[8] != 0);
                    if (looksLikeQuestion)
                    {
                        var answer = Client110QuestPackets.ReadQuestionAnswer(packet.Body);
                        command = new LocalQuestAnswerCommand(answer.Id, answer.Answer);
                        isQuestionAnswer = true;
                    }
                    else
                    {
                        var trigger = Client110QuestPackets.ReadTriggerRequest(packet.Body);
                        bool isClientAction = quests.Get(trigger.QuestId)?.Kind == LocalQuestKind.ClientAction;
                        if (trigger.HasExplicitTrigger && trigger.Trigger > byte.MaxValue && !isClientAction)
                        {
                            await SendAckAsync(context, 33, packet.Sequence, LocalQuestsPackets.Rejected(7), token);
                            await context.RecordResultAsync("Client110QuestsRejected",
                                $"quest={trigger.QuestId}; trigger=0x{trigger.Trigger:X}; reason=Trigger outside legacy byte range");
                            return new("Client110QuestsRejected", "Trigger outside legacy byte range");
                        }

                        byte triggerByte = trigger.HasExplicitTrigger ? (byte)(trigger.Trigger & 0xFF) : (byte)0;
                        byte increment = trigger.HasIncrement ? trigger.Increment : (byte)0;
                        command = new LocalQuestTriggerCommand(trigger.QuestId, triggerByte, increment)
                        {
                            HasExplicitTrigger = trigger.HasExplicitTrigger
                        };
                    }
                    break;
                }
                case 34:
                {
                    var complete = LocalQuestsPackets.ReadComplete(packet.Body);
                    command = new LocalQuestCompleteCommand(complete.Id, complete.Selection, complete.Multiplier, complete.Tail);
                    break;
                }
                default:
                    throw new ProtocolException("Unregistered 110CN quest opcode");
            }

            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Unexpected quest owner result");

            await context.RecordResultAsync("Client110Quests" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = packet.Opcode,
                outcome.QuestId,
                outcome.Reason,
                Error = outcome.FailureError,
                outcome.Remaining,
                outcome.ExperienceAward,
                QuestionAnswer = isQuestionAnswer,
                Level = outcome.Account.Selected?.Level,
                Revision = outcome.Account.Selected?.Revision
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Quest account lease lost");

            if (openHidden)
            {
                bool accepted = outcome.Result == LocalGameplayStatus.Accepted;
                await SendAckAsync(context, packet.Opcode, packet.Sequence,
                    Client110QuestPackets.OpenHiddenQuestAck(hiddenId, accepted, outcome.Error), token);
                if (accepted && outcome.QuestReply != LocalQuestReply.Suppressed
                    && outcome.Account.Selected is { } selected)
                {
                    await SendNoticeAsync(context, Client110QuestPackets.OpenHiddenQuestNoticeOpcode, packet.Sequence,
                        Client110QuestPackets.HiddenQuestOpened(hiddenId), token);
                    if (outcome.QuestReply == LocalQuestReply.FullProjection)
                    {
                        Client110QuestTownArrival.Reset(context, outcome.QuestId);
                        await SendActiveQuestsAsync(context, packet.Sequence, selected, quests, outcome.Assets, token);
                    }
                }
                return new("Client110Quests" + outcome.Result, outcome.Reason);
            }

            if (outcome.QuestReply == LocalQuestReply.Suppressed)
            {
                return new(packet.Opcode == 33
                    ? "Client110QuestsTriggerReplaySuppressed"
                    : "Client110QuestsAcceptReplaySuppressed", outcome.Reason);
            }

            if (outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, LocalQuestsPackets.Rejected(outcome.Error), token);
                return new("Client110Quests" + outcome.Result, outcome.Reason);
            }

            var character = outcome.Account.Selected;
            var definition = quests.Get(outcome.QuestId);

            if (packet.Opcode == 31)
            {
                // The original-scene recovery intentionally withholds this active
                // move quest. A replayed successful C31 ACK would register its
                // native accept/hide action again before the lists can repair it.
                if(outcome.QuestReply==LocalQuestReply.AckOnly&&character is not null
                    &&LocalQuestNpcProjection.SuppressedQuests(character).Contains(outcome.QuestId))
                {
                    await SendAckAsync(context,31,packet.Sequence,LocalQuestsPackets.Rejected(7),token);
                    await ProjectQuestsInternalAsync(context,packet.Sequence,character,quests,outcome.Assets,token,unlockSpecialChannelQuests);
                    return new("Client110QuestsAcceptReplaySuppressed",outcome.Reason);
                }
                LocalQuestAcceptItemWire[] acceptItems = definition is { AcceptItems.IsEmpty: false } && outcome.Assets is { } acceptAssets
                    ? LocalQuestAcceptanceItems.Project(definition, acceptAssets)
                        .Select(i => new LocalQuestAcceptItemWire(i.Slot, i.Template, i.Count))
                        .ToArray()
                    : [];
                await SendAckAsync(context, 31, packet.Sequence,
                    LocalQuestsPackets.Accepted(outcome.QuestId, outcome.Remaining, acceptItems), token);
                if (outcome.QuestReply == LocalQuestReply.AckOnly)
                    return new("Client110Quests" + outcome.Result, outcome.Reason);

                if (outcome.Result == LocalGameplayStatus.Accepted)
                    Client110QuestTownArrival.Reset(context, outcome.QuestId);

                if (character is not null)
                {
                    if(Client110QuestNpcProjection.Needed(character,priorAccount?.Selected))
                        await ProjectQuestsInternalAsync(context,packet.Sequence,character,quests,outcome.Assets,token,unlockSpecialChannelQuests);
                    else
                    {
                        await SendActiveQuestsAsync(context, packet.Sequence, character, quests, outcome.Assets, token);
                        await SendAvailableQuestsAsync(context, packet.Sequence, character, quests, outcome.Assets, token);
                    }
                }
                if (acceptItems.Length > 0 && outcome.Assets is { } grantedAssets)
                    await SendOrdinaryBagAsync(context, packet.Sequence, grantedAssets, token);

                if (outcome.Result == LocalGameplayStatus.Accepted && outcome.Remaining == 0)
                    await Client110QuestTownArrival.ProjectAsync(context, priorAccount, packet.Sequence, quests, token, outcome.QuestId);

                return new("Client110Quests" + outcome.Result, outcome.Reason);
            }

            if (packet.Opcode == 32)
            {
                await SendAckAsync(context, 32, packet.Sequence, LocalQuestsPackets.Abandoned(outcome.QuestId), token);
                Client110QuestTownArrival.Reset(context, outcome.QuestId);
                if (character is not null)
                {
                    if(Client110QuestNpcProjection.Needed(character,priorAccount?.Selected))
                        await ProjectQuestsInternalAsync(context,packet.Sequence,character,quests,outcome.Assets,token,unlockSpecialChannelQuests);
                    else
                    {
                        await SendActiveQuestsAsync(context, packet.Sequence, character, quests, outcome.Assets, token);
                        await SendAvailableQuestsAsync(context, packet.Sequence, character, quests, outcome.Assets, token);
                    }
                }
                return new("Client110Quests" + outcome.Result, outcome.Reason);
            }

            if (packet.Opcode == 33)
            {
                await SendAckAsync(context, 33, packet.Sequence,
                    LocalQuestsPackets.Triggered(outcome.QuestId, outcome.Remaining), token);
                Client110QuestTownArrival.RecordTriggered(context, outcome.Account, definition, outcome.Remaining);
                // Native ACK33 (0x3f9c673) already updates GrowthGuideManager (0x3e0f80) in place;
                // skipping full N561 avoids C33 burst amplification and prevents Group1==0 from clearing QuestMgr+0x1b0.
                if (character is not null && outcome.QuestReply == LocalQuestReply.FullProjection && !LocalQuestsRules.IsGrowthGuide(definition))
                    await SendActiveQuestsAsync(context, packet.Sequence, character, quests, outcome.Assets, token);
                if (definition is { Kind: LocalQuestKind.Cinematic }
                    && context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready, DungeonCleared: true })
                {
                    await Client110DungeonModule.TryCinematicMovieSettlementAsync(
                        context, packet.Sequence, quests, token, questCallback: true);
                }
                return new("Client110Quests" + outcome.Result, outcome.Reason);
            }

            // Opcode 34: quest completion
            var awakening = outcome.Result == LocalGameplayStatus.Completed ? definition?.AwakeningAward : null;
            byte expertJob = outcome.Result == LocalGameplayStatus.Completed ? definition?.ExpertJobAward ?? 0 : (byte)0;
            bool leveledUp = character is not null && priorLevel is { } oldLevel && character.Level != oldLevel;
            bool crossedMastery = character is not null
                && LocalEntryModule.CrossedMasteryLevel(LocalEntryModule.View(character), outcome.ExperienceAward);
            bool cappedMasteryGain = character is not null
                && character.Gameplay.Progression.ExperiencePresentation is { } questPolicy
                && character.Level >= questPolicy.MaximumLevel
                && outcome.ExperienceAward > 0;
            bool growthSent = false;

            if (character is not null && (awakening is not null || expertJob != 0))
            {
                if (leveledUp || crossedMastery || cappedMasteryGain)
                {
                    await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                    growthSent = true;
                }
                await SendNoticeAsync(context, 2, packet.Sequence,
                    LocalActorProjection.Mode0(context, LocalEntryModule.View(character)), token);
                await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);
                if (expertJob != 0)
                    await LocalExpertJobModule.ProjectAsync(context, packet.Sequence, character, token, expertJobs);
            }

            byte[] completeBody = expertJob != 0 && character is not null
                ? LocalExpertJobPackets.QuestCompleted(outcome.QuestId, outcome.ExperienceAward, expertJob,
                    LocalSkillsModule.PageRows(character.Gameplay, 0), LocalSkillsModule.PageRows(character.Gameplay, 1))
                : awakening is not null && character is not null
                ? LocalQuestsPackets.AwakeningCompleted(outcome.QuestId, outcome.ExperienceAward, awakening.Stage,
                    character.Gameplay.Skills.Select(row => new LocalSkillWireRow(row.Slot, row.Id, row.Level)).ToArray())
                : definition is { Id: 2674, Kind: LocalQuestKind.DuelTraining, TpAward: 2 }
                ? LocalQuestsPackets.TrainingCompleted(outcome.QuestId, outcome.ExperienceAward)
                : LocalQuestsPackets.Completed(outcome.QuestId, outcome.ExperienceAward);

            await SendAckAsync(context, 34, packet.Sequence, completeBody, token);

            if (character is not null)
            {
                var (syncedChar, syncedAssets, growthSynced) = await EnsureGrowthGuideSyncedAsync(context, character, outcome.Assets, quests, token);
                await ProjectQuestsInternalAsync(context, packet.Sequence, syncedChar, quests, syncedAssets, token, unlockSpecialChannelQuests,
                    triggerGrowthGuideScan: growthSynced);
            }

            if (outcome.Assets is { } completedAssets
                && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, completedAssets)))
            {
                await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, priorAssets, completedAssets, token);
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, priorAssets, completedAssets, token);
            }
            if (character is not null && definition is not null && outcome.Assets is { } petAssets
                && petAssets.Receipts.TryGetValue(LocalDailyQuestRules.CompletionKey(character.Gameplay, definition), out var petReceipt)
                && !petReceipt.SpecialGrants.IsDefaultOrEmpty && petReceipt.SpecialGrants.Any(row => row.Pet is not null))
            {
                await Client110AssetsSkillsModule.ProjectPetBagAndCreatures110Async(context, packet.Sequence, character, petAssets, token);
            }
            if (outcome.PremiumChanged && outcome.Assets is { } completedPremiumAssets)
            {
                await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, completedPremiumAssets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            }

            bool slotUnlocked = character is not null
                && LocalEquipmentSlotRules.UnlockMask(character.Gameplay.Quests) != priorSlotMask;

            if (character is not null && !growthSent && (leveledUp || crossedMastery))
            {
                // Native 110CN N37 (0x3fd6d45) must precede N2 Mode 0 so the client sees oldLevel != newLevel.
                await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                growthSent = true;
                await SendNoticeAsync(context, 2, packet.Sequence,
                    LocalActorProjection.Mode0(context, LocalEntryModule.View(character)), token);
                if (slotUnlocked)
                {
                    await SendNoticeAsync(context, 2, packet.Sequence,
                        LocalActorProjection.Mode1(context, LocalEntryModule.View(character), true), token);
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(
                        context, packet.Sequence, character, outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>(), token);
                }
            }
            else if (character is not null && slotUnlocked)
            {
                if (!growthSent && cappedMasteryGain)
                {
                    await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                    growthSent = true;
                }
                var actor = LocalEntryModule.View(character);
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode0(context, actor), token);
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, actor, true), token);
                await Client110AssetsSkillsModule.ProjectAllWorn188Async(
                    context, packet.Sequence, character, outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>(), token);
            }
            else if (character is not null && !growthSent && cappedMasteryGain)
            {
                await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
            }

            return new("Client110Quests" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class PastQuestsHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            bool preview = packet.Opcode == 1422;
            uint target = preview ? LocalPastQuestsPackets.ReadPreview(packet.Body) : 0u;
            if (!preview)
                LocalPastQuestsPackets.ReadComplete(packet.Body);

            if (preview && target != 0)
            {
                var ticketResult = await context.Session.SubmitAsync(new LocalQuestTicketPreviewCommand(target), token);
                var ticketOutcome = ticketResult.Outcome as LocalQuestTicketOutcome
                    ?? throw new ProtocolException("Quest ticket preview returned an unexpected owner result");
                if (ticketOutcome.Result == LocalQuestTicketStatus.LeaseLost)
                    throw new ProtocolException("Quest ticket account lease lost");
                bool ticketOk = ticketOutcome.Result == LocalQuestTicketStatus.Preview;
                await SendAckAsync(context, 1422, packet.Sequence, LocalQuestTicketPackets.PreviewResult(ticketOk), token);
                await context.RecordResultAsync("Client110QuestTicketPreview" + ticketOutcome.Result, JsonSerializer.Serialize(new
                {
                    Target = target,
                    ticketOutcome.Reason
                }));
                return new("Client110QuestTicketPreview" + ticketOutcome.Result, ticketOutcome.Reason);
            }

            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(new LocalPastQuestsCommand(preview, target), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Unexpected past quest owner result");

            await context.RecordResultAsync("Client110PastQuests" + outcome.Result, JsonSerializer.Serialize(new
            {
                Preview = preview,
                Target = target,
                outcome.Reason,
                Revision = outcome.Account.Selected?.Revision,
                Cleared = outcome.Account.Selected?.Gameplay.Quests.Cleared.Count
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Past quest account lease lost");

            bool success = outcome.Result is LocalGameplayStatus.Unchanged or LocalGameplayStatus.Completed;
            if (preview)
            {
                await SendAckAsync(context, 1422, packet.Sequence, LocalPastQuestsPackets.PreviewResult(success), token);
            }
            else if (success && outcome.Account.Selected is { } character)
            {
                var assets = outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                // Native N561 with an empty ordinary list clears the completed-quest
                // lookup too. Restore N342 last, as on town entry, or local dungeon
                // gates see every skipped prerequisite as incomplete until relog.
                await ProjectQuestsInternalAsync(context, packet.Sequence, character, quests, assets, token, unlockSpecialChannelQuests);
                if (outcome.Assets is { } afterAssets
                    && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, afterAssets)))
                {
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, priorAssets, afterAssets, token);
                }
            }

            return new("Client110PastQuests" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class QuestSkipByButtonHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110QuestSkipByButtonRequest request;
            try { request = Client110QuestPackets.ReadQuestSkipByButton(packet.Body); }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110QuestPackets.QuestSkipByButtonOpcode, packet.Sequence,
                    Client110QuestPackets.QuestSkipByButtonAck(accepted: false), token);
                return new("Client110QuestSkipRejected", ex.Message);
            }

            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(
                new LocalQuestSkipByButtonCommand(request.GroupId, request.StartQuestId, request.EndQuestId), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Unexpected quest skip owner result");

            await context.RecordResultAsync("Client110QuestSkip" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.GroupId,
                request.StartQuestId,
                request.EndQuestId,
                outcome.Reason,
                Revision = outcome.Account.Selected?.Revision,
                Cleared = outcome.Account.Selected?.Gameplay.Quests.Cleared.Count
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Quest skip account lease lost");

            bool success = outcome.Result is LocalGameplayStatus.Unchanged or LocalGameplayStatus.Completed;
            await SendAckAsync(context, Client110QuestPackets.QuestSkipByButtonOpcode, packet.Sequence,
                Client110QuestPackets.QuestSkipByButtonAck(success, outcome.Error), token);
            if (success && outcome.Account.Selected is { } character)
            {
                var assets = outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                await ProjectQuestsInternalAsync(context, packet.Sequence, character, quests, assets, token, unlockSpecialChannelQuests);
                if (outcome.Assets is { } afterAssets
                    && (priorAssets is null || !LocalItemRules.SameAssets(priorAssets, afterAssets)))
                {
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, priorAssets, afterAssets, token);
                }
            }

            return new("Client110QuestSkip" + outcome.Result, outcome.Reason);
        }
    }

    // Native C885 (0x3326de0) 打开南瓜球的杂货箱等时空石商店；ACK885 (0x3326350) 成功固定 193B：
    // U8(1) + U32(npcId) + [I32(count) + I32[30](particularItemIds)] + 64B 零，底部“物品交换”列表由它驱动。
    private sealed class TradingSystemOpenHandler(ILocalCommerceCatalog? commerce) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint npc;
            try
            {
                npc = Client110CommercePackets.ReadTradingSystem110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.TradingSystemOpcode, packet.Sequence,
                    Client110CommercePackets.TradingSystemOpenRejected(4), token);
                await context.RecordResultAsync("Client110TradingSystemRejected", ex.Message);
                return new("Client110TradingSystemRejected", ex.Message);
            }

            if (commerce?.TradingSystemTrade is not { } trade || !trade.Merchants.Contains(npc))
            {
                await SendAckAsync(context, Client110CommercePackets.TradingSystemOpcode, packet.Sequence,
                    Client110CommercePackets.TradingSystemOpenRejected(4), token);
                await context.RecordResultAsync("Client110TradingSystemRejected", $"opcode=885; npc={npc}; reason=merchant");
                return new("Client110TradingSystemRejected", "Trading system merchant is unavailable");
            }

            await SendAckAsync(context, Client110CommercePackets.TradingSystemOpcode, packet.Sequence,
                Client110CommercePackets.TradingSystemOpenAccepted(npc, trade.ParticularItemIds(npc)), token);
            await context.RecordResultAsync("Client110TradingSystemOpened", $"opcode=885; npc={npc}");
            return new("Client110TradingSystemOpened", null);
        }
    }

    private sealed class NpcBuyHandler(Client110DaphneShelf? daphne, Client110SeriaShelf? seria) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalNpcBuyRequest buy;
            try
            {
                buy = Client110CommercePackets.ReadBuy110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.BuyOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(0), token);
                await context.RecordResultAsync("Client110CommerceRejected", $"opcode=21; reason={ex.Message}");
                return new("Client110CommerceRejected", ex.Message);
            }

            if (buy.Shop != 0)
            {
                var outcome = await ExecuteNpcBuyAsync(context, packet, buy, Client110CommercePackets.BuyOpcode, token);
                if (seria is not null && Client110SeriaShelf.Matches(buy))
                    await seria.RefreshAsync(context, packet.Sequence, token);
                return outcome;
            }

            // Only the native Daphne request is allowed to use shop zero in ReadBuy110.
            long? week = daphne?.CurrentWeek(context);
            if (week is null)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                if (daphne is not null)
                    await daphne.RefreshAsync(context, packet.Sequence, null, token);
                return new("Client110CommerceRejected", "Daphne weekly shelf needs refresh");
            }
            var result = await ExecuteNpcBuyAsync(context, packet, buy, packet.Opcode, token, week);
            await daphne!.RefreshAsync(context, packet.Sequence, week, token);
            return result;
        }
    }

    private sealed class NpcMaterialBuy742Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110MaterialBuyRequest materialBuy;
            try
            {
                materialBuy = Client110CommercePackets.ReadMaterialBuy742(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.BuyOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(0), token);
                await context.RecordResultAsync("Client110CommerceRejected", $"opcode=742; reason={ex.Message}");
                return new("Client110CommerceRejected", ex.Message);
            }

            // C742 can carry a material quantity in place of the NPC. Keep the original
            // Lost Land shop binding for this command only. C21 carries an explicit NPC.
            uint lostLandMerchant = LocalDungeonCommerceRules.LostLandShopNpc(materialBuy.Shop);
            var buy = new LocalNpcBuyRequest(
                materialBuy.TemplateId,
                materialBuy.Count,
                materialBuy.Shop,
                lostLandMerchant != 0 ? lostLandMerchant : materialBuy.NpcOrRequiredCount);
            return await ExecuteNpcBuyAsync(context, packet, buy, Client110CommercePackets.MaterialBuyOpcode, token);
        }
    }

    internal static ValueTask ProjectValorTraceCountsAsync(RouteContext context,ushort sequence,LocalValorTraceCounts counts,CancellationToken token)
        => SendNoticeAsync(context,Client110CommercePackets.ValorTraceCountsOpcode,sequence,
            Client110CommercePackets.ValorTraceCounts(counts.Npc,counts.GoldUsed,counts.MedalsUsed),token);

    private static async ValueTask<RouteResult> ExecuteNpcBuyAsync(
        RouteContext context,
        WirePacket packet,
        LocalNpcBuyRequest buy,
        ushort requestOpcode,
        CancellationToken token,
        long? displayedWeek = null)
    {
        var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var result = await context.Session.SubmitAsync(
            new LocalNpcBuyCommand(packet.Sequence, buy.TemplateId, buy.Count, buy.Npc, buy.Shop)
                { DisplayedWeek = displayedWeek, BuyKind = buy.BuyKind }, token);
        var outcome = result.Outcome as LocalCommerceOutcome
            ?? throw new ProtocolException("Commerce owner omitted its result");

        await context.RecordResultAsync("Client110Commerce" + outcome.Result, JsonSerializer.Serialize(new
        {
            Opcode = requestOpcode,
            buy.Npc,
            buy.Shop,
            buy.TemplateId,
            buy.Count,
            outcome.Reason,
            Error = outcome.FailureError
        }));

        if (outcome.Result == LocalCommerceStatus.LeaseLost)
            throw new ProtocolException("Commerce account owner is retired");

        if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
        {
            await SendAckAsync(context, Client110CommercePackets.BuyOpcode, packet.Sequence,
                LocalCommercePackets.Rejected(outcome.Error), token);
            return new("Client110Commerce" + outcome.Result, outcome.Reason);
        }

        var assets = outcome.Assets ?? throw new ProtocolException("Commerce result omitted its committed assets");
        var allItems = LocalItemRules.All(assets);
        uint medal = checked((uint)allItems
            .Where(r => r.Location == 0 && r.Slot == 2 && r.Template.TemplateId == 2)
            .Sum(r => (long)r.Count));

        if (outcome.Grants.IsDefaultOrEmpty)
        {
            if (!outcome.PremiumChanged)
                throw new ProtocolException("NPC purchase omitted actual grant rows");
            var contractView = LocalEquipmentSelectionPackets.CommerceView(
                new LocalBagItemView(0, buy.TemplateId, buy.Count, 0, []));
            await SendAckAsync(context, Client110CommercePackets.BuyOpcode, packet.Sequence,
                Client110CommercePackets.BuyAccepted(ClampGoldU32(assets.Gold), medal, ClampU32(assets.Cera), contractView), token);
            if (!outcome.ExchangeCounts.IsDefaultOrEmpty)
            {
                var countRows = outcome.ExchangeCounts.Select(r => (r.Group, r.Product, r.Purchased)).ToArray();
                await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence,
                    Client110MallGiftPackets.ShopPurchaseCount6Tables(countRows), token);
            }
            await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
            await Client110AssetsSkillsModule.ProjectAccountCargoChange110Async(context, packet.Sequence, beforeAssets, assets, token,
                force: outcome.RefreshAccountCargo);
            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token,
                force: outcome.RefreshCommonInventory);
            await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            return new("Client110Commerce" + outcome.Result, outcome.Reason);
        }

        var first = outcome.Grants[0];
        var row = allItems.Single(r => r.InstanceId == first.InstanceId);

        var firstView = LocalEquipmentSelectionPackets.CommerceView(
            LocalAssetsModule.ItemView(row) with
            {
                Slot = first.Slot,
                TemplateId = first.TemplateId,
                CountOrQuality = row.Template.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass
                    ? first.Granted
                    : row.Attributes.QualitySeed
            });

        await SendAckAsync(context, Client110CommercePackets.BuyOpcode, packet.Sequence,
            Client110CommercePackets.BuyAccepted(ClampGoldU32(assets.Gold), medal, ClampU32(assets.Cera), firstView), token);

        if (outcome.ValorTraceCounts is { } traceCounts)
            await ProjectValorTraceCountsAsync(context,packet.Sequence,traceCounts,token);

        foreach (var extra in outcome.Grants.Skip(1))
        {
            var added = allItems.Single(r => r.InstanceId == extra.InstanceId);
            if (added.Location is 0 or 2 or 12 or 0x31)
            {
                await SendNoticeAsync(context, 14, packet.Sequence,
                    Client110AssetsPackets.OrdinaryBagDelta(added.Location, [LocalAssetsModule.ItemView(added)]), token);
            }
        }

        if (!outcome.ExchangeCounts.IsDefaultOrEmpty)
        {
            var countRows = outcome.ExchangeCounts.Select(r => (r.Group, r.Product, r.Purchased)).ToArray();
            await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence,
                Client110MallGiftPackets.ShopPurchaseCount6Tables(countRows), token);
        }

        await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
        await Client110AssetsSkillsModule.ProjectAccountCargoChange110Async(context, packet.Sequence, beforeAssets, assets, token,
            force: outcome.RefreshAccountCargo);
        await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token,
            force: outcome.RefreshCommonInventory);
        await Client110AssetsSkillsModule.ProjectWeiyangInventoryChanges110Async(context, packet.Sequence, beforeAssets, assets, token);
        if (outcome.PremiumChanged)
            await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
        return new("Client110Commerce" + outcome.Result, outcome.Reason);
    }

    private sealed class NpcSellHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalSaleRequest sale;
            try
            {
                sale = LocalCommercePackets.ReadSale(packet.Body, allowClient110Lists: true);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, 22, packet.Sequence, LocalCommercePackets.Rejected(4), token);
                await context.RecordResultAsync("Client110CommerceRejected",
                    $"opcode=22; reason={ex.Message}; bodyLen={packet.Body.Length}; bodyHex={Convert.ToHexString(packet.Body.AsSpan(0, Math.Min(packet.Body.Length, 48)))}");
                return new("Client110CommerceRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var soldSnapshots = new List<(LocalSaleRow Line, LocalItemAsset? Item)>(sale.Rows.Length);
            if (beforeAssets is not null)
            {
                var beforeItems = LocalItemRules.All(beforeAssets);
                foreach (var line in sale.Rows)
                {
                    var item = beforeItems.SingleOrDefault(a => a.Location == line.List && a.Slot == line.Slot);
                    soldSnapshots.Add((line, item));
                }
            }

            var command = new LocalSellCommand(
                packet.Sequence,
                sale.Npc,
                sale.Shop,
                sale.Rows.Select(r => new LocalSaleInput(r.List, r.Slot, r.Count)).ToImmutableArray())
            {
                AllowClient110Lists = true,
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };

            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its result");

            long saleDiagNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await context.RecordResultAsync("Client110Commerce" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = 22,
                sale.Npc,
                sale.Shop,
                Rows = sale.Rows.Length,
                Items = outcome.Result == LocalCommerceStatus.Sold
                    ? null
                    : soldSnapshots.Select(s => new
                    {
                        s.Line.List,
                        s.Line.Slot,
                        RequestedCount = s.Line.Count,
                        TemplateId = s.Item?.Template.TemplateId,
                        ActualCount = s.Item?.Count,
                        Locked = s.Item?.Attributes.Locked,
                        ExpiresAt = s.Item?.Attributes.ExpiresAt,
                        Expired = s.Item is not null && LocalFixedExpirationPolicy.EffectiveExpiry(s.Item) is { } exp && exp <= saleDiagNow
                    }).ToArray(),
                outcome.Reason,
                Error = outcome.FailureError
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendAckAsync(context, 22, packet.Sequence, LocalCommercePackets.Rejected(outcome.Error), token);
                return new("Client110Commerce" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Commerce result omitted its committed assets");
            await SendAckAsync(context, 22, packet.Sequence,
                LocalCommercePackets.Sold(ClampGoldU32(assets.Gold),
                    sale.Rows.Select(r => new LocalSaleRow(r.List, r.Slot, r.Count, 0)).ToArray()), token);

            await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            await Client110AssetsSkillsModule.ProjectWeiyangInventoryChanges110Async(context, packet.Sequence, beforeAssets, assets, token);
            if (sale.Rows.Any(r => r.List == 7) && outcome.Account.Selected is { } soldCharacter)
                await Client110AssetsSkillsModule.ProjectPetBagAndCreatures110Async(context, packet.Sequence, soldCharacter, assets, token);

            if (outcome.ValorTraceCounts is { } traceCounts)
            {
                await ProjectValorTraceCountsAsync(context,packet.Sequence,traceCounts,token);
                return new("Client110Commerce" + outcome.Result, outcome.Reason);
            }

            await SendRepurchaseListAsync(context, packet.Sequence, RepurchaseRows(context, outcome.Account), token);
            return new("Client110Commerce" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class RepurchaseHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110RepurchaseRequest request;
            try
            {
                request = Client110CommercePackets.ReadRepurchaseRequest(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.RepurchaseOpcode, packet.Sequence,
                    Client110CommercePackets.RepurchaseRejected(0), token);
                await context.RecordResultAsync("Client110RepurchaseRejected", ex.Message);
                return new("Client110RepurchaseRejected", ex.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is null || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, Client110CommercePackets.RepurchaseOpcode, packet.Sequence,
                    Client110CommercePackets.RepurchaseRejected(0), token);
                await context.RecordResultAsync("Client110RepurchaseRejected", "No active character owner");
                return new("Client110RepurchaseRejected", "No active character owner");
            }

            var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(new Client110RepurchaseCommand(
                packet.Sequence, request.Index, request.NpcId, context.NativeRequestPosition)
                { IsNew = context.NativeRequestIsNew }, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Repurchase owner omitted its result");
            if (outcome.Result is not (LocalCommerceStatus.Bought or LocalCommerceStatus.Replayed)
                || outcome.Assets is not { } assets || outcome.Grants is not [{ Location: 0 } grant, ..])
            {
                await SendAckAsync(context, Client110CommercePackets.RepurchaseOpcode, packet.Sequence,
                    Client110CommercePackets.RepurchaseRejected(outcome.Error), token);
                await context.RecordResultAsync("Client110RepurchaseRejected", outcome.Reason);
                return new("Client110RepurchaseRejected", outcome.Reason);
            }
            await SendAckAsync(context, Client110CommercePackets.RepurchaseOpcode, packet.Sequence,
                Client110CommercePackets.RepurchaseAccepted(grant.Slot), token);
            await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, before, assets, token);
            await SendRepurchaseListAsync(context, packet.Sequence, RepurchaseRows(context, outcome.Account), token);
            await context.RecordResultAsync("Client110RepurchaseAccepted",
                $"index={request.Index}; npc={request.NpcId}; slot={grant.Slot}; template={grant.TemplateId}; count={grant.Granted}");
            return new("Client110RepurchaseAccepted", outcome.Result.ToString());
        }
    }

    private sealed class ExperienceBookHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110ExperienceBookRequest request;
            try
            {
                request = Client110CommercePackets.ReadExperienceBook(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.ExperienceBookOpcode, packet.Sequence,
                    LocalExperienceBookPackets.Rejected(), token);
                await context.RecordResultAsync("Client110ExperienceBookRejected", ex.Message);
                return new("Client110ExperienceBookRejected", ex.Message);
            }

            byte? priorLevel = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Level;
            var result = await context.Session.SubmitAsync(
                new LocalExperienceBookCommand(packet.Sequence, request.Slot), token);
            var outcome = result.Outcome as LocalExperienceItemOutcome
                ?? throw new ProtocolException("Experience item owner omitted its result");

            if (outcome.Result == LocalExperienceItemStatus.LeaseLost)
                throw new ProtocolException("Experience item account owner is retired");

            byte[] ackBody = outcome.Result == LocalExperienceItemStatus.Used
                ? outcome.SkillPointAward > 0
                    ? Client110CommercePackets.ExperienceBookAccepted(request.Slot, outcome.SkillPointAward, Client110CommercePackets.ExperienceBookKindSkillPoint)
                    : outcome.TraitPointAward > 0
                        ? Client110CommercePackets.ExperienceBookAccepted(request.Slot, outcome.TraitPointAward, Client110CommercePackets.ExperienceBookKindTraitPoint)
                        : Client110CommercePackets.ExperienceBookAccepted(request.Slot, outcome.ExperienceAward, outcome.MasteryAward)
                : LocalExperienceBookPackets.Rejected();
            await SendAckAsync(context, Client110CommercePackets.ExperienceBookOpcode, packet.Sequence, ackBody, token);

            if (outcome.Result is LocalExperienceItemStatus.Rejected or LocalExperienceItemStatus.PersistenceFailure)
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(LocalExperienceItemModule.BookFailure(outcome.Result, outcome.Reason)), token);
            }
            else if (outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Experience item omitted its committed character or inventory");

                bool leveledUp = priorLevel is { } oldLevel && character.Level != oldLevel;
                var actor = LocalEntryModule.View(character);
                bool crossedMastery = outcome.Result == LocalExperienceItemStatus.Used
                    && LocalEntryModule.CrossedMasteryLevel(actor, outcome.ExperienceAward);
                bool cappedMasteryGain = outcome.Result == LocalExperienceItemStatus.Used
                    && character.Gameplay.Progression.ExperiencePresentation is { } expPolicy
                    && character.Level >= expPolicy.MaximumLevel
                    && outcome.ExperienceAward > 0;

                if (outcome.InDungeon || leveledUp || crossedMastery || cappedMasteryGain || outcome.MasteryAward)
                    await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);

                if (!outcome.InDungeon)
                {
                    await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode0(context, actor), token);
                    await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, actor, true, assets), token);
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, character, assets, token);
                    await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);
                    var (syncedChar, syncedAssets, growthSynced) = await EnsureGrowthGuideSyncedAsync(context, character, assets, quests, token);
                    await ProjectQuestsInternalAsync(context, packet.Sequence, syncedChar, quests, syncedAssets, token, unlockSpecialChannelQuests,
                        triggerGrowthGuideScan: growthSynced);
                }

                await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            }

            await context.RecordResultAsync("Client110ExperienceBook" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.Slot,
                request.CountOrFlag,
                outcome.ExperienceAward,
                outcome.SkillPointAward,
                outcome.TraitPointAward,
                outcome.InDungeon,
                outcome.Reason,
                Level = outcome.Account.Selected?.Level
            }));
            return new("Client110ExperienceBook" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class BoxOpenHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalGiftBoxUseRequest selected;
            try
            {
                selected = LocalCommercePackets.ReadGiftBoxUse(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.BoxOpenOpcode, packet.Sequence,
                    Client110CommercePackets.BoxOpenRejected(0), token);
                await context.RecordResultAsync("Client110BoxOpenRejected", ex.Message);
                return new("Client110BoxOpenRejected", ex.Message);
            }

            var command = new LocalCashPackageOpenCommand(packet.Sequence, selected.Slot)
            {
                RequestOpcode = Client110CommercePackets.BoxOpenOpcode,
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
            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its result");

            await context.RecordResultAsync("Client110BoxOpen" + outcome.Result, JsonSerializer.Serialize(new
            {
                selected.Slot,
                selected.OpenCount,
                outcome.OpenedBoxTemplate,
                outcome.Reason,
                outcome.GiftFailure
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                ushort error = outcome.Result == LocalCommerceStatus.Rejected
                    && outcome.GiftFailure == LocalGiftFailure.Inventory
                    && packet.Body.Length != 91
                    ? (ushort)4
                    : (ushort)0;
                await SendAckAsync(context, Client110CommercePackets.BoxOpenOpcode, packet.Sequence,
                    Client110CommercePackets.BoxOpenRejected(error), token);
                return new("Client110BoxOpen" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Commerce result omitted its committed assets");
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

            await SendAckAsync(context, Client110CommercePackets.BoxOpenOpcode, packet.Sequence, ackBody, token);
            await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
            await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token,
                force: outcome.RefreshCommonInventory);
            await Client110AssetsSkillsModule.ProjectWeiyangInventoryChanges110Async(context, packet.Sequence, beforeAssets, assets, token);

            if (outcome.RefreshPersonalCargo && assets.PersonalCargoCapacity > 0)
            {
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence,
                    Client110AssetsPackets.Cargo(2, assets.PersonalCargoCapacity,
                        BuildCargoItems(assets, 2, assets.PersonalCargoCapacity)), token);
            }
            if (outcome.PremiumChanged)
            {
                await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            }

            return new("Client110BoxOpen" + outcome.Result, outcome.Reason);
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
                                    throw new ProtocolException("Gift result omitted a committed special instance");
                                quantity = special.Template.Kind == LocalSpecialItemKind.Avatar
                                    ? 1u
                                    : row.Pet?.NativeSerial ?? row.Attributes.QualitySeed;
                            }
                            else
                            {
                                if (!grantedById.TryGetValue(reward.TemplateId, out var queue) || !queue.TryDequeue(out var row))
                                    throw new ProtocolException("Gift result omitted a committed equipment instance");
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

    private sealed class LevelTicketHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalLevelTicketRequest use;
            try
            {
                use = LocalLevelTicketPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110CommercePackets.LevelTicketOpcode, packet.Sequence,
                    Client110CommercePackets.LevelTicketRejected(), token);
                await context.RecordResultAsync("Client110LevelTicketRejected", ex.Message);
                return new("Client110LevelTicketRejected", ex.Message);
            }

            var result = await context.Session.SubmitAsync(
                new LocalLevelTicketCommand(packet.Sequence, use.Slot, use.List), token);
            var outcome = result.Outcome as LocalLevelTicketOutcome
                ?? throw new ProtocolException("Level ticket owner omitted its result");

            if (outcome.Result == LocalExperienceItemStatus.LeaseLost)
                throw new ProtocolException("Level ticket owner is retired");

            byte[] ackBody = outcome.Result == LocalExperienceItemStatus.Used
                ? Client110CommercePackets.LevelTicketAccepted(use, outcome.Experience, outcome.Sp, outcome.Tp)
                : Client110CommercePackets.LevelTicketRejected();
            await SendAckAsync(context, Client110CommercePackets.LevelTicketOpcode, packet.Sequence, ackBody, token);

            if (outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Level ticket omitted committed character or inventory");

                var actor = LocalEntryModule.View(character);
                await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode0(context, actor), token);
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, actor, true, assets), token);
                await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, character, assets, token);
                await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);
                var (syncedChar, syncedAssets, growthSynced) = await EnsureGrowthGuideSyncedAsync(context, character, assets, quests, token);
                await ProjectQuestsInternalAsync(context, packet.Sequence, syncedChar, quests, syncedAssets, token, unlockSpecialChannelQuests,
                    triggerGrowthGuideScan: growthSynced);
                await SendOrdinaryBagAsync(context, packet.Sequence, syncedAssets ?? assets, token);
            }

            await context.RecordResultAsync("Client110LevelTicket" + outcome.Result, JsonSerializer.Serialize(new
            {
                use.Slot,
                use.List,
                outcome.Experience,
                outcome.Sp,
                outcome.Tp,
                outcome.Reason,
                Level = outcome.Account.Selected?.Level
            }));
            return new("Client110LevelTicket" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class ClassChangeHandler(ILocalQuestCatalog quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            bool replacement = packet.Opcode == LocalClassChangePackets.ReplacementOpcode;
            bool ticket = packet.Opcode == Client110CommercePackets.ClassChangeScrollOpcode;

            byte grow;
            SessionCommand command;
            try
            {
                if (ticket)
                {
                    var request = Client110CommercePackets.ReadClassChangeScroll(packet.Body);
                    grow = request.Grow;
                    command = new LocalClassTicketCommand(request.Slot, grow, request.Mode);
                }
                else if (replacement)
                {
                    var request = LocalClassChangePackets.ReadReplacement(packet.Body);
                    grow = request.Grow;
                    command = new LocalClassReplacementCommand(grow, request.Mode);
                }
                else
                {
                    var request = LocalClassChangePackets.Read(packet.Body);
                    grow = request.Grow;
                    command = new LocalClassChangeCommand(grow);
                }
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, LocalClassChangePackets.Rejected(7), token);
                await context.RecordResultAsync("Client110ClassChangeRejected", $"opcode={packet.Opcode}; reason={ex.Message}");
                return new("Client110ClassChangeRejected", ex.Message);
            }

            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Class-change executor returned an unexpected result");

            await context.RecordResultAsync("Client110ClassChange" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = packet.Opcode,
                RequestedGrow = grow,
                Replacement = replacement,
                Ticket = ticket,
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Class-change owner lease lost");

            bool success = outcome.Result is LocalGameplayStatus.ClassChanged or LocalGameplayStatus.Unchanged;
            if (success && outcome.Account.Selected is { } character)
            {
                // Native ACK 1880/777/494 consumers read committed actor growType and skills before completing.
                var actor = LocalEntryModule.View(character);
                await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode0(context, actor), token);
                if (replacement || ticket)
                {
                    await SendNoticeAsync(context, 2, packet.Sequence, LocalActorProjection.Mode1(context, actor, true, outcome.Assets), token);
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(context, packet.Sequence, character, outcome.Assets, token);
                }

                await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);
                var (syncedChar, syncedAssets, growthSynced) = await EnsureGrowthGuideSyncedAsync(context, character, outcome.Assets, quests, token);
                await ProjectQuestsInternalAsync(context, packet.Sequence, syncedChar, quests, syncedAssets, token, unlockSpecialChannelQuests,
                    triggerGrowthGuideScan: growthSynced);

                if ((replacement || ticket) && outcome.Assets is { } assets)
                    await SendOrdinaryBagAsync(context, packet.Sequence, assets, token);
            }

            byte[] reply = replacement
                ? LocalClassChangePackets.ReplacementResult(
                    success ? 0 : outcome.Error,
                    outcome.Account.Selected?.Gameplay.ClassReplacementCount ?? 0)
                : success
                    ? LocalClassChangePackets.Accepted()
                    : LocalClassChangePackets.Rejected(outcome.Error);
            await SendAckAsync(context, packet.Opcode, packet.Sequence, reply, token);
            return new("Client110ClassChange" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class ImageCommunicationHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            const uint feeGold = Client110CommercePackets.ImageCommunicationFeeGold;
            var effect = await context.Session.SubmitAsync(
                new LocalImageCommunicationCommand(packet.Sequence, feeGold), token);
            var outcome = effect.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Image communication executor returned an unexpected result");
            await context.RecordResultAsync("Client110ImageCommunication" + outcome.Result, outcome.Reason);
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Image communication owner lease lost");
            if (outcome.Result == LocalGameplayStatus.Accepted && outcome.Assets is { } assets)
            {
                uint remainingGold = checked((uint)Math.Min(uint.MaxValue, assets.Gold));
                await SendAckAsync(context, Client110CommercePackets.ImageCommunicationUseOpcode, packet.Sequence,
                    Client110CommercePackets.ImageCommunicationAccepted(feeGold, remainingGold), token);
                return new("Client110ImageCommunicationAccepted", $"fee={feeGold},remaining={remainingGold}");
            }

            await SendAckAsync(context, Client110CommercePackets.ImageCommunicationUseOpcode, packet.Sequence,
                Client110CommercePackets.ImageCommunicationRejected(outcome.Error == 0 ? 1u : outcome.Error), token);
            return new("Client110ImageCommunication" + outcome.Result, outcome.Reason);
        }
    }
}
