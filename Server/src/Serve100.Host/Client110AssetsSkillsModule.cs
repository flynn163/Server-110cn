using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Host business adapter for M2 (inventory/equipment/sort, skills/command locks/manual commands,
/// and mailbox/player-mail). Strictly emits 188B item rows (N13/N14/N97), 1028B command locks (N376/C439),
/// 1B/3B ACK331, non-protobuf C20 sort, 64-bit C95/ACK95 mail claims, and 4B-tail ACK324 recipient lookup.
/// </summary>
public static class Client110AssetsSkillsModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Action<IEnumerable<LocalInventorySortSource>>? prepareSort = null,
        ILocalQuestCatalog? quests = null,
        byte mailServerGroup = 1,
        bool unlockSpecialChannelQuests = false)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);
        _ = prepareSort;
        return EnumerateRoutes(entryRoutes, quests, mailServerGroup, unlockSpecialChannelQuests);
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> EnumerateRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        ILocalQuestCatalog? quests,
        byte mailServerGroup,
        bool unlockSpecialChannelQuests)
    {
        foreach (var route in entryRoutes)
        {
            yield return route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: 120 or 143 }
                ? new KeyValuePair<RouteKey, IFrameHandler>(route.Key, new EntryProjectionHandler(route.Value))
                : route;
        }

        foreach (var route in CommandRoutes(quests, mailServerGroup, unlockSpecialChannelQuests: unlockSpecialChannelQuests))
            yield return route;
    }

    internal static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> CommandRoutes(
        ILocalQuestCatalog? quests = null,
        byte mailServerGroup = 1,
        Action<IEnumerable<uint>>? prepareClones = null,
        bool unlockSpecialChannelQuests = false)
    {
        // Inventory / equipment / special assets (avatar/pet/artifact/talisman/weiyang jade) / sort / discard / drop / item-lock
        yield return Route(Client110AssetsPackets.DiscardCommandOpcode, new DiscardHandler(quests, unlockSpecialChannelQuests));
        yield return Route(Client110ItemLockPackets.DropItemOpcode, new DropItem47Handler(quests, unlockSpecialChannelQuests));
        yield return Route(19, new MoveHandler(prepareClones, quests, unlockSpecialChannelQuests));
        yield return Route(Client110AssetsPackets.SortCommandOpcode, new SortHandler(quests, unlockSpecialChannelQuests));
        var bagSortLock = new BagSortLockHandler();
        yield return Route(Client110AssetsPackets.BagSortLockOpcode, bagSortLock);
        yield return Route(Client110AssetsPackets.BagSortUnlockOpcode, bagSortLock);
        var itemLock = new ItemLockHandler();
        yield return Route(Client110ItemLockPackets.ItemLockOpcode, itemLock);
        yield return Route(Client110ItemLockPackets.ItemUnlockOpcode, itemLock);
        yield return Route(Client110ItemLockPackets.ItemUnlockCancelOpcode, itemLock);
        yield return Route(Client110ItemLockPackets.UseLimitCubeOpcode, new UseLimitCube338Handler());
        var runeSocketHandler = new RuneSocketHandler110(quests, unlockSpecialChannelQuests);
        yield return Route(1651, runeSocketHandler);
        yield return Route(1652, runeSocketHandler);

        // Skills / command locks / manual commands / quick-slot sort
        var skillHandler = new SkillHandler(quests);
        yield return Route(28, skillHandler);
        yield return Route(29, skillHandler);
        yield return Route(260, skillHandler);
        yield return Route(483, skillHandler);
        yield return Route(Client110SkillsMailPackets.CommandLockSaveOpcode, new CommandLocksHandler());
        yield return Route(Client110PreferencePackets.UiLayoutSaveOpcode, new CooldownLayoutHandler());
        yield return Route(Client110SkillsMailPackets.SkillAdditionalDataOpcode, new SkillAdditionalDataHandler());
        yield return Route(Client110SkillsMailPackets.ManualCommandSaveOpcode, new CommandSaveHandler());
        yield return Route(Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, new CommandAllDefaultHandler());
        yield return Route(LocalComboPackets.UploadOpcode, new ComboChainHandler());
        yield return Route(778, new QuickSlotSortHandler());

        // Mailbox / player mail
        yield return Route(Client110SkillsMailPackets.OpenMailboxOpcode, new OpenMailboxHandler());
        yield return Route(Client110SkillsMailPackets.ReceiveMailOpcode, new ReceiveMailHandler());
        yield return Route(Client110SkillsMailPackets.MailStateChangeOpcode, new MailStateChangeHandler());
        yield return Route(Client110SkillsMailPackets.FedExMailStateChangeOpcode, new FedExMailStateChangeHandler());
        yield return Route(Client110SkillsMailPackets.RecipientLookupOpcode, new RecipientLookupHandler(mailServerGroup));
        var sendPlayerMailHandler = new SendPlayerMailHandler(mailServerGroup);
        yield return Route(94, sendPlayerMailHandler);
        yield return Route(315, sendPlayerMailHandler);
    }

    public static LocalBagItemView[] BuildBagViews(LocalAssetsSnapshot assets, byte location)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return LocalItemRules.All(assets)
            .Where(row => row.Location == location)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
    }

    public static async ValueTask ProjectBagAsync(RouteContext context, ushort seq, LocalAssetsSnapshot assets, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(assets);

        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, OrdinaryBagPacket110(assets), token);
        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, CargoPacket110(assets, 2), token);
        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, CargoPacket110(assets, 0x31), token);
        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, CargoPacket110(assets, 12), token);
        // List 44 is shared. An open Fate event also needs the empty snapshot to clear the previous character.
        var arad = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Adventure.Arad;
        var list44 = context.Client110Fate?.Definition is { EventId: LocalFatePackets.EventId, ArchivedEventReactivated: true }
            ? LocalFateModule.CollectionPacket(assets, arad, client110: true)
            : BuildAccountMaterialInventoryChangePacket110(null, assets, arad, force: true);
        if (list44 is not null)
            await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, list44, token);
        // Native N13 clears the selected container before iterating its rows, including count 0.
        // Emit 188B N13(list=47) (including worn slot 200 / virtual worn slots 201..208) and N13(list=48) on login.
        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, WeiyangOddBagPacket110(assets), token);
        await NoticeAsync(context, seq, Client110EntryPackets.CargoNoticeOpcode, WeiyangCompassBagPacket110(assets), token);

        var worn = BuildBagViews(assets, 3);
        if (worn.Length > 0)
            await NoticeAsync(context, seq, 14, Client110AssetsPackets.OrdinaryWornDelta(worn), token);
    }

    public static async ValueTask ProjectSkillsAsync(RouteContext context, ushort seq, LocalCharacter character, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(character);

        var displayed = LocalSkillBuilds.Display(character, LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
        await NoticeAsync(context, seq, Client110SkillsMailPackets.CommandLockNoticeOpcode,
            BuildCommandLockNotice(context, displayed), token);
        await LocalSkillsModule.ProjectAsync(context, seq, character, token, rebuildCombos: true);
        // N2079 replaces the client's cached skill additional-data vector (On/Off flags).
        // Always emit after N19 so skill objects exist and character switching clears prior entries.
        byte[] additionalData = displayed.Gameplay.SkillAdditionalData?.ToArray() ?? new byte[Client110SkillsMailPackets.SkillAdditionalDataBytes];
        await NoticeAsync(context, seq, Client110SkillsMailPackets.SkillAdditionalDataNoticeOpcode,
            Client110SkillsMailPackets.SkillAdditionalDataNotice(additionalData), token);
    }

    private static byte[] BuildCommandLockNotice(RouteContext context, LocalCharacter displayed)
    {
        var body = Client110SkillsMailPackets.CommandLockNoticeFromStored(
            displayed.Gameplay.CommandLocks is { } locks ? locks.AsSpan() : EmptyCommandLocks());
        var profiles = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.KeyProfiles110;
        if (profiles != null && profiles.CharacterCooldowns.TryGetValue(displayed.Id, out var layout))
            Client110PreferencePackets.ApplyCharacterCooldownLayout(body, layout.AsSpan());
        return body;
    }

    internal static async ValueTask ProjectEntryAsync(
        LocalAccountSnapshot? before,
        WirePacket packet,
        RouteContext context,
        RouteResult result,
        CancellationToken token)
    {
        if (!context.Client110Bridge)
            return;

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { } selected)
            return;

        bool sameSelected = before is { Phase: LocalEntryPhase.Selected, Selected: { } prior }
            && before.OwnerGuid == account.OwnerGuid
            && before.Epoch == account.Epoch
            && prior.Id == selected.Id;
        bool initialTown = sameSelected
            && (account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                || result.Outcome == "LocalEntryDuelLoading"
                || (result.Outcome == "LocalEntrySpecialLobbyLoading"
                    && LocalSpecialChannelRules.CanProjectAssets(account, context.Session.Snapshot.Get<LocalChannelState>())));

        if (initialTown)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not null && run.Owner == account.OwnerGuid && run.Epoch == account.Epoch && run.CharacterId == selected.Id
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return;

            var character = selected;
            bool preProjectedSkills = character.Gameplay.Initialized;
            if (!character.Gameplay.Initialized || character.Gameplay.Progression.Hp == 0)
            {
                var initialized = await context.Session.SubmitAsync(new LocalGameplayInitializeCommand(), token);
                if (initialized.Outcome is not LocalGameplayOutcome { Result: LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged } initOutcome)
                    throw new ProtocolException("110CN selected character gameplay initialization failed");
                character = initOutcome.Account.Selected ?? character;
            }

            var recovered = await context.Session.SubmitAsync(new LocalAutomaticAwakeningRecoverCommand(), token);
            if (recovered.Outcome is not LocalGameplayOutcome { Result: LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged } recovery)
                throw new ProtocolException("110CN selected character automatic awakening recovery failed");
            character = recovery.Account.Selected ?? character;
            if (recovery.Result == LocalGameplayStatus.Initialized)
                preProjectedSkills = false;

            if (!preProjectedSkills)
                await ProjectSkillsAsync(context, packet.Sequence, character, token);

            // A one-step entry already restored N173. Two-step entries restore it at Ready.
            if (result.Outcome is "LocalEntryTownEntered" or "LocalEntryOculusEntered" or "LocalEntryRaidEntered")
                await ProjectCooldownLayoutAsync(context, packet.Sequence, account, character, token);

            var projection = await context.Session.SubmitAsync(new LocalAssetsReadCommand(), token);
            if (projection.Outcome is not LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } assets } assetsOutcome)
            {
                var failedOutcome = projection.Outcome as LocalAssetsOutcome;
                await context.RecordResultAsync("Client110AssetsProjectionFailed",
                    $"result={failedOutcome?.Result}; reason={failedOutcome?.Reason}; entry={result.Outcome}");
                if (failedOutcome?.Result == LocalAssetsStatus.LeaseLost)
                    throw new ProtocolException($"110CN asset projection LeaseLost: {failedOutcome.Reason ?? "character lease retired"}");
                throw new ProtocolException($"110CN asset projection failed ({failedOutcome?.Result}): {failedOutcome?.Reason ?? "unexpected outcome"}");
            }
            if (account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                && LocalInventoryExpiryRules.HasRetirableExpired(assets, DateTimeOffset.UtcNow))
            {
                var retired = await context.Session.SubmitAsync(new LocalInventoryExpiryCommand(), token);
                if (retired.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } cleaned })
                    assets = cleaned;
            }
            await ProjectBagAsync(context, packet.Sequence, assets, token);
            await ProjectItemLocksOnEntryAsync(context, packet.Sequence, assets, token);
            var currentAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>() ?? account;
            if (currentAccount.Selected is not null)
                await ProjectMailbox110Async(context, packet.Sequence, currentAccount, token, reset: true);
            return;
        }

        // 特殊频道在 Loading 时只允许读库存，到 Ready 才能冻结大厅位置并提交清理。
        if (result.Outcome == "LocalEntrySpecialLobbyReady")
            await RefreshValorTracesAsync(context, packet.Sequence, DateTimeOffset.UtcNow, null, token);

        if (result.Outcome is "LocalEntryTownReady" or "LocalEntryDuelReady" or "LocalEntrySpecialLobbyReady" or "LocalEntryOculusReady" or "LocalEntryRaidReady")
        {
            // LocalEntryModule emitted a second N2 Mode 1 (full: true) for *Ready while skipping legacy RuneRefresh
            // in Client110Bridge mode; restore 188B worn slots + talismans/runes immediately after Mode 1.
            var readyAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var currentReadyAssets = readyAssets is not null && readyAssets.BelongsTo(account) ? readyAssets : null;
            await ProjectAllWorn188Async(
                context,
                packet.Sequence,
                selected,
                currentReadyAssets,
                token,
                includeRunes: LocalSpecialAssetsModule.HasRuneRows(selected));

            var displayed = LocalSkillBuilds.Display(selected, LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
            if (displayed.Gameplay.CommandLocks is { } configuration && LocalSkillsPackets.HasAttackTypeOverride(configuration.AsSpan()))
            {
                await NoticeAsync(context, packet.Sequence, Client110SkillsMailPackets.CommandLockNoticeOpcode,
                    BuildCommandLockNotice(context, displayed), token);
            }
            await ProjectCooldownLayoutAsync(context, packet.Sequence, account, selected, token);
        }
    }

    // N173 writes the same options as N2315. Apply the widget once after N173 and N19,
    // including when the new character has no saved layout. Never reapply on C439.
    private static async ValueTask ProjectCooldownLayoutAsync(RouteContext context, ushort sequence,
        LocalAccountSnapshot account, LocalCharacter character, CancellationToken token)
    {
        var profile = LocalSkillBuilds.Display(character, LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
        var ui = Client110PreferencePackets.RestoreUiLayout(account.Client110GameOptions.AsSpan(),
            profile.Gameplay.CommandLocks.GetValueOrDefault().AsSpan(), account.KeyProfiles110.AccountCooldown.AsSpan(),
            account.KeyProfiles110.CharacterCooldowns.ContainsKey(character.Id));
        await NoticeAsync(context, sequence, Client110PreferencePackets.AccountUiLayoutNoticeOpcode, ui.Account, token);
        await NoticeAsync(context, sequence, Client110PreferencePackets.UiLayoutScopeNoticeOpcode, ui.Scope, token);
    }

    // Called under the session projection gate. Defer the weekly reset while the player is in combat.
    internal static async ValueTask<bool> RefreshValorTracesAsync(RouteContext context, ushort sequence,
        DateTimeOffset now, LocalValorTraceTrade? trade, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        if (snapshot.Get<LocalAccountSnapshot>() is not { Selected: not null } account
            || snapshot.Get<LocalAssetsSnapshot>() is not { } before || !before.BelongsTo(account))
            return false;
        var scene = account.Phase == LocalEntryPhase.Selected
            ? LocalChannelTownScene.CaptureTown(snapshot, context.Session.Id, account) : null;
        if (!LocalChannelTownScene.ReadyTownOrClient110Lobby(account, scene)
            || !LocalAssetsRules.CanMove(account, snapshot.Get<LocalDungeonState>(), snapshot.Get<LocalTownRecovery>(), scene))
            return false;

        var assets = before;
        if (LocalInventoryExpiryRules.HasRetirableExpired(before, now, valorTracesOnly: true))
        {
            var result = await context.Session.SubmitAsync(new LocalInventoryExpiryCommand { ValorTracesOnly = true }, token);
            if (result.Outcome is not LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } cleaned })
            {
                if (result.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.LeaseLost })
                    throw new ProtocolException("Valor trace expiry lost the account lease");
                await context.RecordResultAsync("Client110ValorTraceExpiryFailed", (result.Outcome as LocalAssetsOutcome)?.Reason);
                return false;
            }
            assets = cleaned;
            await ProjectOrdinaryBagChange110Async(context, sequence, before, assets, token);
            foreach (byte list in new byte[] { 2, LocalItemRules.ExtendedPersonalCargoLocation, 12 })
                if (BuildCargoChangePacket110(before, assets, list) is { } body)
                    await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode, body, token);
        }
        if (trade is not null)
            await Client110QuestsCommerceModule.ProjectValorTraceCountsAsync(context, sequence, trade.Counts(assets, now), token);
        return true;
    }

    // 在线安全锁解锁倒计时到期自动结算：无到期项时零分配秒退，到期后走既有串行队列落库并推送 N252。
    internal static async ValueTask<bool> SettleExpiredItemLocksAsync(RouteContext context, ushort sequence,
        DateTimeOffset now, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        var assets = snapshot.Get<LocalAssetsSnapshot>();
        long nowUnix = now.ToUnixTimeSeconds();
        if (account is not { Selected: not null } || assets is null || !assets.BelongsTo(account))
            return true;
        if (!LocalItemLockRules.HasExpiredUnlock(account, assets, nowUnix))
            return true;

        var scene = account.Phase == LocalEntryPhase.Selected
            ? LocalChannelTownScene.CaptureTown(snapshot, context.Session.Id, account) : null;
        if (!LocalChannelTownScene.ReadyTownOrClient110Lobby(account, scene)
            || !LocalAssetsRules.CanMove(account, snapshot.Get<LocalDungeonState>(), snapshot.Get<LocalTownRecovery>(), scene))
            return false;

        var expireEffect = await context.Session.SubmitAsync(new LocalClient110ItemLockExpireCommand(nowUnix), token);
        if (expireEffect.Outcome is not LocalAssetsOutcome expireOutcome)
            return false;
        if (expireOutcome.Result == LocalAssetsStatus.LeaseLost)
            throw new ProtocolException("Item lock expiry lost the account lease");
        if (expireOutcome.Result != LocalAssetsStatus.Projected)
            return false;

        foreach (var (list, slot) in expireOutcome.UnlockedItemSlots)
        {
            await NoticeAsync(context, sequence, Client110ItemLockPackets.ItemUnlockNoticeOpcode,
                Client110ItemLockPackets.ItemUnlockNotice(list, slot), token);
        }
        return true;
    }

    private sealed class EntryProjectionHandler(IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var before = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result = await entry.HandleAsync(packet, context, token);
            await ProjectEntryAsync(before, packet, context, result, token);
            return result;
        }
    }

    private sealed class MoveHandler(Action<IEnumerable<uint>>? prepareClones, ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Client110Bridge)
            {
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C19", unlockSpecialChannelQuests);
                await SettleExpiredItemLocksAsync(context, packet.Sequence, DateTimeOffset.UtcNow, token);
            }
            var dto = LocalAssetsPackets.ReadMove(packet.Body);
            uint destinationTemplate = dto.DestinationInstance;
            bool implicitDestination = context.Client110Bridge && dto.Count == 1
                && destinationTemplate == 0 && dto.DestinationStack == 0;
            if (implicitDestination)
            {
                if (dto.SourceList == 0
                    && dto.DestinationList == 3
                    && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } currentAssets)
                {
                    var wornTarget = LocalItemRules.All(currentAssets)
                        .SingleOrDefault(row => row.Location == 3 && row.Slot == dto.DestinationSlot);
                    if (wornTarget is not null)
                        destinationTemplate = wornTarget.Template.TemplateId;
                }
                else if (dto.DestinationSlot != ushort.MaxValue
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets is { } currentSpecial)
                {
                    byte normalizedDestList = dto.DestinationList == 17 ? (byte)3 : dto.DestinationList;
                    if (normalizedDestList is 1 or 3 or 7 or 46)
                    {
                        var specialTarget = currentSpecial.Items
                            .SingleOrDefault(row => row.Location == normalizedDestList && row.Slot == dto.DestinationSlot);
                        if (specialTarget is not null)
                            destinationTemplate = specialTarget.Template.TemplateId;
                    }
                }
            }
            var command = new LocalAssetMove(
                packet.Sequence, dto.SourceList, dto.SourceSlot, dto.SourceInstance, dto.Count,
                dto.DestinationList, dto.DestinationSlot, destinationTemplate, dto.DestinationStack,
                dto.ActorIndex, dto.State0, dto.State1)
            {
                Client110ImplicitDestination = implicitDestination,
                Client110WearMove = context.Client110Bridge
            };

            if (LocalSpecialMoveRules.IsSpecialRoute(command))
                return await HandleSpecialMoveAsync(packet, context, dto, command, prepareClones, quests, unlockSpecialChannelQuests, token);

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(new LocalAssetsMoveCommand(command), token);
            var outcome = result.Outcome as LocalAssetsOutcome
                ?? throw new ProtocolException("Asset owner returned an unexpected result");
            await context.RecordResultAsync("Client110Assets" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                command.SourceList,
                command.SourceSlot,
                command.SourceTemplate,
                command.Count,
                command.DestinationList,
                command.DestinationSlot,
                command.DestinationTemplate,
                command.DestinationStack,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalAssetsStatus.LeaseLost)
                throw new ProtocolException("Asset account owner is retired");

            if (outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
            {
                await ReplyAsync(context, 19, packet.Sequence, LocalAssetsPackets.MoveRejected110(dto.SourceList, dto.DestinationList), token);
                if (command.SourceList == 47 && command.DestinationList == 47 && outcome.Assets is { } oddAssets
                    && oddAssets.Current(outcome.Account) && oddAssets.AccountRevision == outcome.Account.AssetRevision)
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, WeiyangOddBagPacket110(oddAssets), token);
                if (outcome.ReassertMoveSlots && outcome.Assets is { } checkedAssets
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } owner
                    && checkedAssets.Current(owner) && checkedAssets.AccountRevision == owner.AssetRevision)
                {
                    (byte List, ushort Slot)[] endpoints = [(command.SourceList, command.SourceSlot), (command.DestinationList, command.DestinationSlot)];
                    var rows = LocalItemRules.All(checkedAssets);
                    var bagSlots = endpoints.Where(end => end.List == 0 && end.Slot is >= 3 and <= 374)
                        .Select(end => end.Slot).Distinct().ToArray();
                    if (bagSlots.Length != 0)
                    {
                        var bagRows = rows.Where(row => row.Location == 0 && bagSlots.Contains(row.Slot))
                            .Select(LocalAssetsModule.ItemView).ToArray();
                        var clearedBag = bagSlots.Except(bagRows.Select(item => item.Slot)).ToArray();
                        await NoticeAsync(context, packet.Sequence, 14,
                            Client110AssetsPackets.OrdinaryBagDelta(0, bagRows, clearedBag), token);
                    }

                    var wornSlots = endpoints.Where(end => end.List == 3
                            && (LocalItemRules.OrdinaryWearSlots.Contains(end.Slot) || end.Slot == LocalOffhandWeaponRules.Slot))
                        .Select(end => end.Slot).Distinct().ToArray();
                    if (wornSlots.Length != 0)
                    {
                        var wornRows = rows.Where(row => row.Location == 3 && wornSlots.Contains(row.Slot))
                            .Select(LocalAssetsModule.ItemView).ToArray();
                        var clearedWorn = wornSlots.Except(wornRows.Select(item => item.Slot)).ToArray();
                        await NoticeAsync(context, packet.Sequence, 14,
                            Client110AssetsPackets.OrdinaryBagDelta(3, wornRows, clearedWorn), token);
                    }

                    foreach (byte cargoList in new[] { command.SourceList, command.DestinationList }
                        .Distinct()
                        .Where(list => list is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation))
                    {
                        await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode,
                            CargoPacket110(checkedAssets, cargoList), token);
                    }
                }
                return new("Client110Assets" + outcome.Result, outcome.Reason);
            }

            if (outcome.Result is not (LocalAssetsStatus.Moved or LocalAssetsStatus.Replayed)
                || outcome.Assets is not { } assets || outcome.Move is not { } move)
                throw new ProtocolException("Asset result omitted its committed projection");

            // ACK19 exchanges the two client objects before N14 rebuilds them. Retire a
            // moving safety indicator while the original object still occupies that slot.
            // Use only committed endpoints (the client may omit the worn template).
            bool wearMove = command.Client110WearMove && (move.SourceList, move.DestinationList) is (0, 3) or (3, 0);
            LocalItemAsset? bagItem = null, wornItem = null;
            if (wearMove)
            {
                ushort bagSlot = move.SourceList == 0 ? move.SourceSlot : move.DestinationSlot;
                ushort wornSlot = move.SourceList == 3 ? move.SourceSlot : move.DestinationSlot;
                var items = LocalItemRules.All(assets);
                bagItem = items.SingleOrDefault(i => i.Location == 0 && i.Slot == bagSlot);
                wornItem = items.SingleOrDefault(i => i.Location == 3 && i.Slot == wornSlot);
                if (outcome.Result == LocalAssetsStatus.Moved && bagItem is not null && wornItem is not null
                    && bagItem.Attributes.Locked != wornItem.Attributes.Locked)
                {
                    var oldSlot = wornItem.Attributes.Locked ? bagItem : wornItem;
                    await NoticeAsync(context, packet.Sequence, Client110ItemLockPackets.ItemUnlockNoticeOpcode,
                        Client110ItemLockPackets.ItemUnlockNotice(oldSlot.Location, oldSlot.Slot), token);
                }
            }

            await ReplyAsync(context, 19, packet.Sequence,
                LocalAssetsPackets.MoveAccepted(move.SourceList, move.SourceSlot, move.Count, move.DestinationList, move.DestinationSlot), token);

            // DNF.exe 110CN ACK19 (0x3f8ada0 -> 0x3f8b673 -> 0x467f880, 掩码 0x2000000001004) 实证：
            // 客户端收到 11B ACK19 已原生完成普通背包(0)/个人仓(2)/账号金库(12)/扩展仓(0x31) 内的同容器及跨容器移动、合并与交换。
            // 首次成功移动严禁紧跟重发整包全量 N13（单次 30~140KB 且迫使客户端销毁重建全部数百件物品与 UI，连拖 12 件 BUFF 换装极卡）；
            // 仅网络重传 (Replayed) 时按需用 188B N14 (0x3fed210 支持全容器 GetInventory) 精准重断言受影响的 1~2 个槽位。
            bool pureOrdinaryBagOrCargo =
                move.SourceList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                && move.DestinationList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation;
            if (pureOrdinaryBagOrCargo)
            {
                if (outcome.Result != LocalAssetsStatus.Replayed
                    && (beforeAssets is null ? null : LocalEquipmentDurabilityRules.FindQuickSlotCharm(beforeAssets)?.Template.TemplateId)
                        != LocalEquipmentDurabilityRules.FindQuickSlotCharm(assets)?.Template.TemplateId
                    && outcome.Account.Selected is { } charmOwner)
                {
                    uint charmFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, charmOwner, assets);
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.FameUpdateNoticeOpcode,
                        Client110EntryPackets.FameUpdate(charmOwner.Id, charmFame), token);
                }
                if (outcome.Result == LocalAssetsStatus.Replayed)
                {
                    await ReassertOrdinaryMoveSlots110Async(context, packet.Sequence, assets, command, move, token);
                }
                else if (move.Count != command.Count
                    || (command.DestinationSlot != ushort.MaxValue && move.DestinationSlot != command.DestinationSlot))
                {
                    // MergeCargoStacks may spill remainder into extra destination slots while ACK19 only
                    // carries (firstSlot, firstCount). Emit compact 188B N14 deltas for changed slots so
                    // client memory never diverges from the server snapshot.
                    await ReassertOrdinaryMoveDelta110Async(context, packet.Sequence, beforeAssets, assets, command, move, token);
                }
                return new("Client110Assets" + outcome.Result);
            }

            if ((move.SourceList, move.DestinationList) is (0, 3) or (3, 0))
                await ReassertOrdinaryMoveSlots110Async(context, packet.Sequence, assets, command, move, token);
            else if (move.SourceList == 0 || move.DestinationList == 0)
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, OrdinaryBagPacket110(assets), token);

            foreach (byte list in new[] { move.SourceList, move.DestinationList }.Distinct().Where(list => list is 2 or 12 or 0x31))
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, CargoPacket110(assets, list), token);

            if (move.SourceList == LocalWeiyangAssetRules.OddInventory || move.DestinationList == LocalWeiyangAssetRules.OddInventory)
            {
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, WeiyangOddBagPacket110(assets), token);
                if (outcome.Account.Selected is { } jadeOwner && HasCompleteStats(jadeOwner.Stats))
                {
                    var jadeView = LocalEntryModule.View(jadeOwner);
                    await NoticeAsync(context, packet.Sequence, 2, LocalActorProjection.Mode1(context, jadeView, full: true, assets), token);
                    await ProjectAllWorn188Async(context, packet.Sequence, jadeOwner, assets, token);
                    uint jadeFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, jadeOwner, assets);
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.FameUpdateNoticeOpcode,
                        Client110EntryPackets.FameUpdate(jadeOwner.Id, jadeFame), token);
                }
            }

            if (move.SourceList == LocalWeiyangAssetRules.CompassInventory || move.DestinationList == LocalWeiyangAssetRules.CompassInventory)
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, WeiyangCompassBagPacket110(assets), token);

            if (move.SourceList == 3 || move.DestinationList == 3)
            {
                // Native 110CN Mode0 updates appearance summary and may reset worn instances;
                // ALWAYS emit Mode0 BEFORE Mode1, followed by 188B N14(list=3) worn projections.
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                bool inDungeon = run is not null && run.Current(outcome.Account)
                    && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
                if (!inDungeon && outcome.Account.Selected is { } selected && HasCompleteStats(selected.Stats))
                {
                    var view = LocalEntryModule.View(selected);
                    if (move.SourceList == 3 && move.SourceSlot is 12 or 13 || move.DestinationList == 3 && move.DestinationSlot is 12 or 13)
                        await NoticeAsync(context, packet.Sequence, 2, LocalActorProjection.Mode0(context, view), token);
                    await NoticeAsync(context, packet.Sequence, 2, LocalActorProjection.Mode1(context, view, full: true, assets), token);
                    await ProjectAllWorn188Async(context, packet.Sequence, selected, assets, token);
                    uint fame = LocalActorProjection.ResolveClient110Fame(outcome.Account, selected, assets);
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.FameUpdateNoticeOpcode,
                        Client110EntryPackets.FameUpdate(selected.Id, fame), token);
                    await NoticeAsync(context, packet.Sequence, Client110GrowthPackets.EquipmentSpecificityNoticeOpcode,
                        Client110GrowthPackets.EquipmentSpecificityNotice(
                            LocalActorProjection.ResolveClient110EquipmentSpecificity(selected, assets)), token);
                }
                else
                {
                    await NoticeAsync(context, packet.Sequence, 14,
                        Client110AssetsPackets.OrdinaryWornDelta(BuildBagViews(assets, 3)), token);
                }
            }

            if (wearMove)
            {
                // The bag UI also caches a separate per-slot sort pin. Reapply the
                // returning item's own flag after the final bag/worn projections.
                if (bagItem is not null && (LocalInventorySortRules.HasBagSortLock(bagItem)
                    || wornItem is not null && LocalInventorySortRules.HasBagSortLock(wornItem)))
                {
                    ushort opcode = LocalInventorySortRules.HasBagSortLock(bagItem)
                        ? Client110AssetsPackets.BagSortLockOpcode : Client110AssetsPackets.BagSortUnlockOpcode;
                    await ReplyAsync(context, opcode, packet.Sequence,
                        Client110AssetsPackets.BagSortLockReply(0, bagItem.Slot, accepted: true), token);
                }
                await SyncMoveLocksAsync(context, packet.Sequence, move,
                    new[] { bagItem, wornItem }.OfType<LocalItemAsset>().Select(i => (i.Location, i.Slot, i.Attributes)), token);
            }
            return new("Client110Assets" + outcome.Result);
        }

        // N251 stores locks by slot. Clear the vacated lock before publishing its new slot.
        private static async ValueTask SyncMoveLocksAsync(RouteContext context, ushort sequence, LocalAssetMoveResult move,
            IEnumerable<(byte List, ushort Slot, LocalItemAttributes Attributes)> items, CancellationToken token)
        {
            static byte Bag(byte list) => list == 17 ? (byte)3 : list;
            var a = (Bag(move.SourceList), move.SourceSlot);
            var b = (Bag(move.DestinationList), move.DestinationSlot);
            var locked = new List<Client110ItemLockEntry>(2);
            bool atA = false, atB = false;
            foreach (var (list, slot, attr) in items)
            {
                if (!attr.Locked || ((list, slot) != a && (list, slot) != b)) continue;
                atA |= (list, slot) == a;
                atB |= (list, slot) == b;
                var until = (uint)Math.Clamp(attr.UnlockAt ?? 0, 0L, uint.MaxValue);
                locked.Add(new(list, slot, until == 0 ? (byte)1 : (byte)2, until));
            }
            if (locked.Count == 0) return;
            if (atA != atB)
            {
                var (list, slot) = atA ? b : a;
                await NoticeAsync(context, sequence, Client110ItemLockPackets.ItemUnlockNoticeOpcode,
                    Client110ItemLockPackets.ItemUnlockNotice(list, slot), token);
            }
            await NoticeAsync(context, sequence, Client110ItemLockPackets.ItemLockListNoticeOpcode,
                Client110ItemLockPackets.ItemLockListNotice(locked), token);
        }

        private static async ValueTask ReassertOrdinaryMoveSlots110Async(
            RouteContext context,
            ushort sequence,
            LocalAssetsSnapshot assets,
            LocalAssetMove command,
            LocalAssetMoveResult move,
            CancellationToken token)
        {
            var allRows = LocalItemRules.All(assets);
            var slotsByList = new (byte List, ushort Slot)[]
            {
                (move.SourceList, move.SourceSlot),
                (move.DestinationList, move.DestinationSlot)
            }
            .GroupBy(x => x.List);

            // A populated hover hint also occurs on a merge. Only clear and recreate
            // objects if the committed source actually received the other item.
            bool twoWaySwap = command.SourceTemplate != 0 && command.DestinationTemplate != 0
                && move.DestinationSlot == command.DestinationSlot
                && allRows.Any(r => r.Location == move.SourceList && r.Slot == move.SourceSlot
                    && r.Template.TemplateId == command.DestinationTemplate)
                && (command.SourceTemplate != command.DestinationTemplate || move.Count == 0);
            bool isEquipSwap = (move.SourceList, move.DestinationList) is (0, 3) or (3, 0);
            foreach (var group in slotsByList)
            {
                byte list = group.Key;
                // Worn instances are restored separately, after any Mode0/Mode1 reset.
                if (list == 3) continue;
                ushort[] slots = group.Select(x => x.Slot).Distinct().ToArray();
                if (list == move.DestinationList && TryGetRedirectedBagSlot(command, move, out var hovered))
                    slots = [.. slots, hovered];
                // Auto-unequip may nominate a stale empty bag slot. Reassert its
                // occupant as well as the free slot actually used by the owner.
                if (list == 0 && move.SourceList == 0 && move.DestinationList == 3
                    && move.SourceSlot != command.SourceSlot && command.SourceSlot is >= 3 and <= 374)
                    slots = [move.SourceSlot, command.SourceSlot];
                var present = allRows
                    .Where(row => row.Location == list && slots.Contains(row.Slot))
                    .Select(LocalAssetsModule.ItemView)
                    .ToArray();
                ushort[] cleared = slots.Except(present.Select(row => row.Slot)).ToArray();

                // On 0 <-> 3 equipment swaps, ACK19 already swapped the slot on the client.
                // Sending a delete N14 before re-inserting into list=0 makes the client treat
                // the swapped-out item as newly acquired ("获得[xxx]1个").
                if (twoWaySwap && present.Length > 0 && !(isEquipSwap && list == 0))
                {
                    await NoticeAsync(context, sequence, 14,
                        Client110AssetsPackets.OrdinaryBagDelta(list, [], present.Select(row => row.Slot).ToArray()), token);
                }
                await NoticeAsync(context, sequence, 14,
                    Client110AssetsPackets.OrdinaryBagDelta(list, present, cleared), token);
            }
        }

        // The native drag UI can still hold the item under the cursor after the server
        // chooses a compatible stack elsewhere. Restore that slot on both commit and retry.
        private static bool TryGetRedirectedBagSlot(LocalAssetMove command, LocalAssetMoveResult move, out ushort slot)
        {
            slot = command.DestinationSlot;
            return move.SourceList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                && move.DestinationList == 0 && slot is >= 3 and <= 374 && slot != move.DestinationSlot;
        }

        private static async ValueTask ReassertOrdinaryMoveDelta110Async(
            RouteContext context,
            ushort sequence,
            LocalAssetsSnapshot? beforeAssets,
            LocalAssetsSnapshot afterAssets,
            LocalAssetMove command,
            LocalAssetMoveResult move,
            CancellationToken token)
        {
            if (beforeAssets is null)
            {
                await ReassertOrdinaryMoveSlots110Async(context, sequence, afterAssets, command, move, token);
                return;
            }

            var beforeRows = LocalItemRules.All(beforeAssets);
            var afterRows = LocalItemRules.All(afterAssets);
            foreach (byte list in new[] { move.SourceList, move.DestinationList }.Distinct())
            {
                var beforeBySlot = beforeRows.Where(row => row.Location == list).ToDictionary(row => row.Slot);
                var afterBySlot = afterRows.Where(row => row.Location == list).ToDictionary(row => row.Slot);
                var changedSlots = new HashSet<ushort>();
                if (list == move.SourceList) changedSlots.Add(move.SourceSlot);
                if (list == move.DestinationList)
                {
                    changedSlots.Add(move.DestinationSlot);
                    if (TryGetRedirectedBagSlot(command, move, out var hovered)) changedSlots.Add(hovered);
                }

                foreach (var (slot, afterRow) in afterBySlot)
                {
                    if (!beforeBySlot.TryGetValue(slot, out var beforeRow) || !LocalItemRules.Same(beforeRow, afterRow))
                        changedSlots.Add(slot);
                }
                foreach (ushort slot in beforeBySlot.Keys)
                {
                    if (!afterBySlot.ContainsKey(slot))
                        changedSlots.Add(slot);
                }
                if (changedSlots.Count == 0) continue;

                var present = changedSlots
                    .Where(afterBySlot.ContainsKey)
                    .Select(slot => LocalAssetsModule.ItemView(afterBySlot[slot]))
                    .ToArray();
                ushort[] cleared = changedSlots.Where(slot => !afterBySlot.ContainsKey(slot)).ToArray();
                await NoticeAsync(context, sequence, 14,
                    Client110AssetsPackets.OrdinaryBagDelta(list, present, cleared), token);
            }
        }

        private static async ValueTask<RouteResult> HandleSpecialMoveAsync(
            WirePacket packet,
            RouteContext context,
            EquipmentMoveRequest dto,
            LocalAssetMove request,
            Action<IEnumerable<uint>>? prepareClones,
            ILocalQuestCatalog? quests,
            bool unlockSpecialChannelQuests,
            CancellationToken token)
        {
            if (prepareClones is not null)
            {
                var rows = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets.Items ?? [];
                var endpoints = rows.Where(x => x.Avatar is not null && x.Template.WornSlot <= 10
                    && (x.Location == (request.SourceList == 17 ? 3 : request.SourceList) && x.Slot == request.SourceSlot
                        || x.Location == (request.DestinationList == 17 ? 3 : request.DestinationList) && x.Slot == request.DestinationSlot)).ToArray();
                var ids = endpoints.SelectMany(x => new[] { x.Template.TemplateId, x.Avatar!.Option }).Where(x => x != 0).Distinct().ToArray();
                if (ids.Length > 0)
                {
                    try { await Task.Run(() => prepareClones(ids), token); }
                    catch (InvalidDataException ex)
                    {
                        await ReplyAsync(context, 19, packet.Sequence, LocalAssetsPackets.MoveRejected110(dto.SourceList, dto.DestinationList), token);
                        return new("Client110SpecialAssetsRejected", ex.Message);
                    }
                }
            }

            var effect = await context.Session.SubmitAsync(new LocalSpecialAssetsMoveCommand(request), token);
            var result = effect.Outcome as LocalSpecialAssetsOutcome
                ?? throw new ProtocolException("Special asset owner returned an unexpected result");
            await context.RecordResultAsync("Client110SpecialAssets" + result.Result, JsonSerializer.Serialize(new
            {
                result.Reason,
                Character = result.Account.Selected?.Id,
                Revision = result.Account.Selected?.Revision,
                request.SourceList,
                request.SourceSlot,
                request.DestinationList,
                request.DestinationSlot,
                ClientUI = "NOT_OBSERVED"
            }));

            if (result.Result == LocalSpecialAssetsStatus.LeaseLost)
                throw new ProtocolException("Special asset owner is retired");

            if (result.Result is LocalSpecialAssetsStatus.Rejected or LocalSpecialAssetsStatus.PersistenceFailure)
            {
                await ReplyAsync(context, 19, packet.Sequence, LocalAssetsPackets.MoveRejected110(dto.SourceList, dto.DestinationList), token);
                return new("Client110SpecialAssets" + result.Result, result.Reason);
            }

            if (result.Result is not (LocalSpecialAssetsStatus.Moved or LocalSpecialAssetsStatus.Replayed)
                || result.Move is not { } move || result.Assets is not { } assets)
            {
                throw new ProtocolException("Special move omitted its committed complete projection");
            }

            var c = result.Account.Selected ?? throw new ProtocolException("Special move omitted selected character");
            var state = c.Gameplay.SpecialAssets;

            await ReplyAsync(context, 19, packet.Sequence,
                LocalAssetsPackets.MoveAccepted(move.SourceList, move.SourceSlot, move.Count, move.DestinationList, move.DestinationSlot), token);

            if (move.SourceList == move.DestinationList && move.SourceList is 1 or 7 or 46)
            {
                if (move.SourceList == 1)
                {
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, AvatarBagPacket110(state), token);
                    if (request.Client110WearMove)
                        await SyncMoveLocksAsync(context, packet.Sequence, move,
                            state.Items.Select(i => (i.Location, i.Slot, i.Attributes)), token);
                }
                else if (move.SourceList == 7)
                {
                    await ProjectPetBagAndCreatures110Async(context, packet.Sequence, c, assets, token);
                }
                else
                {
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, RuneBagPacket110(c), token);
                    await NoticeAsync(context, packet.Sequence, 14, RuneWornPacket110(c), token);
                }
                return new("Client110SpecialAssets" + result.Result);
            }

            bool rune = move.SourceList == 46 || move.DestinationList == 46
                || move.SourceList == 3 && move.SourceSlot is >= 34 and <= 36
                || move.DestinationList == 3 && move.DestinationSlot is >= 34 and <= 36;
            bool pet = move.SourceList == 3 && move.SourceSlot is 26 or 33
                || move.DestinationList == 3 && move.DestinationSlot is 26 or 33
                || move.SourceList == 7 || move.DestinationList == 7
                || move.SourceList == 3 && move.SourceSlot is >= 27 and <= 29
                || move.DestinationList == 3 && move.DestinationSlot is >= 27 and <= 29;
            bool avatar = move.SourceList == 1 || move.DestinationList == 1
                || move.SourceList is 3 or 17 && move.SourceSlot <= 11
                || move.DestinationList is 3 or 17 && move.DestinationSlot <= 11;

            if (!rune && (move.SourceList == 0 || move.DestinationList == 0))
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, OrdinaryBagPacket110(assets), token);

            if (avatar)
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, AvatarBagPacket110(state), token);

            if (pet)
                await ProjectPetBagAndCreatures110Async(context, packet.Sequence, c, assets, token);

            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon = run is not null && run.Current(result.Account)
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
            if (!inDungeon && HasCompleteStats(c.Stats))
            {
                var view = LocalEntryModule.View(c);
                if (avatar || pet)
                    await NoticeAsync(context, packet.Sequence, 2, LocalActorProjection.Mode0(context, view), token);
                await NoticeAsync(context, packet.Sequence, 2, LocalActorProjection.Mode1(context, view, full: true, assets), token);
            }

            await ProjectAllWorn188Async(context, packet.Sequence, c, assets, token, includeAvatars: avatar, includePet: pet, includeRunes: rune || LocalSpecialAssetsModule.HasRuneRows(c));
            uint specialFame = LocalActorProjection.ResolveClient110Fame(result.Account, c, assets);
            await NoticeAsync(context, packet.Sequence, Client110EntryPackets.FameUpdateNoticeOpcode,
                Client110EntryPackets.FameUpdate(c.Id, specialFame), token);
            if (avatar && request.Client110WearMove)
                await SyncMoveLocksAsync(context, packet.Sequence, move,
                    state.Items.Select(i => (i.Location, i.Slot, i.Attributes)), token);
            if (rune && LocalQuestsRules.HasWornTalisman(c))
            {
                await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                    context, packet.Sequence, quests,
                    static q => LocalQuestsRules.IsClient110EquippedItemIndexQuest(q) && q.Subtype == 2 && q.Id != 21343,
                    token, unlockSpecialChannelQuests);
            }
            return new("Client110SpecialAssets" + result.Result);
        }
    }

    private sealed class RuneSocketHandler110(
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalRuneSocketCommand command;
            try
            {
                if (packet.Opcode == 1651)
                {
                    var dto = LocalRuneSocketPackets.ReadEquip(packet.Body);
                    command = new LocalRuneEquipCommand(packet.Sequence, dto.Socket, dto.SourceSlot, dto.TemplateId);
                }
                else
                {
                    command = new LocalRuneUnequipCommand(packet.Sequence, LocalRuneSocketPackets.ReadUnequip(packet.Body));
                }
            }
            catch (ProtocolException ex)
            {
                await ReplyAsync(context, packet.Opcode, packet.Sequence, LocalRuneSocketPackets.Rejected(), token);
                return new("Client110RuneSocketRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalSpecialAssetsOutcome
                ?? throw new ProtocolException("Rune socket owner omitted its result");
            await context.RecordResultAsync("Client110RuneSocket" + outcome.Result, JsonSerializer.Serialize(new
            {
                packet.Opcode,
                command.Socket,
                outcome.Reason,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalSpecialAssetsStatus.LeaseLost)
                throw new ProtocolException("Rune socket owner is retired");

            bool accepted = outcome.Result is LocalSpecialAssetsStatus.Moved or LocalSpecialAssetsStatus.Replayed;
            if (!accepted && outcome.Result is not (LocalSpecialAssetsStatus.Rejected or LocalSpecialAssetsStatus.PersistenceFailure))
                throw new ProtocolException("Unexpected rune socket outcome");

            LocalCharacter? committedRuneOwner = null;
            if (accepted)
            {
                committedRuneOwner = outcome.Account.Selected ?? throw new ProtocolException("Rune socket omitted its committed character");
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, RuneBagPacket110(committedRuneOwner), token);
                await NoticeAsync(context, packet.Sequence, 14, RuneWornPacket110(committedRuneOwner), token);
            }

            byte[] reply = accepted
                ? (packet.Opcode == 1651 ? LocalRuneSocketPackets.Equipped(command.Socket) : LocalRuneSocketPackets.Unequipped(command.Socket))
                : LocalRuneSocketPackets.Rejected();
            await ReplyAsync(context, packet.Opcode, packet.Sequence, reply, token);
            if (committedRuneOwner is not null && committedRuneOwner.Id != 0)
            {
                var currentAssets = outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                uint runeFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, committedRuneOwner, currentAssets);
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.FameUpdateNoticeOpcode,
                    Client110EntryPackets.FameUpdate(committedRuneOwner.Id, runeFame), token);
                if (accepted && packet.Opcode == 1651 && LocalQuestsRules.HasSocketedRune(committedRuneOwner))
                {
                    await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                        context, packet.Sequence, quests,
                        static q => LocalQuestsRules.IsClient110EquippedItemIndexQuest(q) && q.Subtype == 2 && q.Id == 21343,
                        token, unlockSpecialChannelQuests);
                }
            }
            return new("Client110RuneSocket" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class DiscardHandler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Client110Bridge)
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C18", unlockSpecialChannelQuests);

            LocalCommerceCommand command;
            LocalDiscardRequest discard;
            try
            {
                discard = LocalInventoryDiscardPackets.Read(packet.Body);
                var rows = discard.Rows
                    .Select(r => new LocalInventoryDiscardLine(r.Action, r.Slot, r.Template, r.Count))
                    .ToImmutableArray();

                if (discard.State <= 2 && rows.All(r => r.Action == 3))
                    command = new LocalEquipmentMaterialConsumeCommand(packet.Sequence, discard.List, discard.Context, discard.State, rows);
                else if (rows.All(r => r.Action == 2))
                    command = new LocalSkillMaterialConsumeCommand(packet.Sequence, discard.List, discard.Context, discard.State, rows) { AllowClient110 = true };
                else if (rows.All(r => r.Action == 1))
                    command = new LocalInventoryDiscardCommand(packet.Sequence, discard.List, discard.Context, discard.State, rows)
                    {
                        AllowClient110Lists = true
                    };
                else
                    throw new ProtocolException("Unsupported 110CN inventory discard/material operation");
            }
            catch (ProtocolException ex)
            {
                await context.RecordResultAsync("Client110DiscardRejected", JsonSerializer.Serialize(new
                {
                    Reason = ex.Message,
                    ClientUI = "NOT_OBSERVED"
                }));
                await ReplyAsync(context, Client110AssetsPackets.DiscardCommandOpcode, packet.Sequence,
                    LocalInventoryDiscardPackets.Rejected(), token);
                return new("Client110DiscardRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its discard result");

            bool isFailure = outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure;
            bool settlementIgnored = isFailure
                && outcome.Result == LocalCommerceStatus.Rejected
                && command is LocalEquipmentMaterialConsumeCommand or LocalSkillMaterialConsumeCommand
                && outcome.Reason is LocalSkillMaterialConsumeRules.DungeonSettling
                    or LocalEquipmentMaterialConsumeRules.RecoveryOrSettlement
                && context.Session.Snapshot.Get<LocalDungeonState>() is { } activeRun
                && context.Session.Snapshot.Get<LocalDungeonSettlementState>() is { } activeSettlement
                && activeSettlement.Current(outcome.Account, activeRun);
            string routeOutcome = settlementIgnored
                ? "Client110DiscardSettlementIgnored"
                : "Client110Discard" + outcome.Result;
            await context.RecordResultAsync(routeOutcome, JsonSerializer.Serialize(new
            {
                Command = command.GetType().Name,
                outcome.Reason,
                Error = outcome.FailureError,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                List = isFailure && !settlementIgnored ? (uint?)discard.List : null,
                Context = isFailure && !settlementIgnored ? (uint?)discard.Context : null,
                State = isFailure && !settlementIgnored ? (byte?)discard.State : null,
                Rows = isFailure && !settlementIgnored ? discard.Rows.Select(r => $"{r.Action}:{r.Slot}:{r.Template}x{r.Count}").ToArray() : null,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (isFailure)
            {
                await ReplyAsync(context, Client110AssetsPackets.DiscardCommandOpcode, packet.Sequence,
                    LocalInventoryDiscardPackets.Rejected(), token);
                if (command is LocalInventoryDiscardCommand)
                {
                    await NoticeAsync(context, packet.Sequence, LocalServerNoticePackets.Opcode,
                        LocalServerNoticePackets.Announcement(DiscardFailureMessage(outcome)), token);
                }
                return new(routeOutcome, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Commerce discard result omitted its committed assets");
            byte[] ackBody = command switch
            {
                LocalEquipmentMaterialConsumeCommand equipmentMaterial => LocalInventoryDiscardPackets.EquipmentMaterialAccepted(
                    equipmentMaterial.Rows.Select(r => new LocalDiscardRow(r.Action, r.Slot, r.Template, r.Count)).ToArray(),
                    allowClient110SharedMaterial: true),
                LocalSkillMaterialConsumeCommand skillMaterial => LocalInventoryDiscardPackets.SkillMaterialAccepted(
                    skillMaterial.Rows.Select(r => new LocalDiscardRow(r.Action, r.Slot, r.Template, r.Count)).ToArray(),
                    allowClient110Materials: true),
                LocalInventoryDiscardCommand discardCmd => LocalInventoryDiscardPackets.Accepted(
                    discardCmd.Rows.Select(r => new LocalDiscardRow(r.Action, r.Slot, r.Template, r.Count)).ToArray(),
                    discardCmd.List),
                _ => throw new ProtocolException("Unsupported 110CN discard command")
            };

            await ReplyAsync(context, Client110AssetsPackets.DiscardCommandOpcode, packet.Sequence, ackBody, token);
            await ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectWeiyangInventoryChanges110Async(context, packet.Sequence, beforeAssets, assets, token);
            if (command is LocalInventoryDiscardCommand specialDiscard && outcome.Account.Selected is { } discardChar)
            {
                if (specialDiscard.List == 7)
                    await ProjectPetBagAndCreatures110Async(context, packet.Sequence, discardChar, assets, token);
                else if (specialDiscard.List == 1)
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode,
                        AvatarBagPacket110(discardChar.Gameplay.SpecialAssets), token);
                else if (specialDiscard.List == 46)
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode,
                        RuneBagPacket110(discardChar), token);
            }
            return new("Client110Discard" + outcome.Result);
        }

        private static string DiscardFailureMessage(LocalCommerceOutcome outcome)
        {
            string reason = outcome.Result == LocalCommerceStatus.PersistenceFailure
                ? "物品保存失败，请稍后重试。"
                : outcome.Reason switch
                {
                    "Inventory discard source template changed" => "该栏位的物品已变化，请重新选择。",
                    "Inventory discard quantity exceeds source" => "丢弃数量超过当前持有数量。",
                    "Inventory discard slot is not open" => "该背包栏位尚未开放。",
                    "Inventory discard item type is unsupported" => "该类型物品暂不支持丢弃。",
                    "Inventory discard permission is unavailable" => "当前规则不允许丢弃该物品。",
                    "Inventory discard resource does not match the item" or "Inventory discard resource policy is unavailable" => "暂时无法确认该物品的丢弃规则。",
                    "Asset source quantity, lock, expiry or identity changed" => "物品已锁定、已到期或数量发生变化，请检查后重试。",
                    "Inventory discard source is absent" => "该位置已没有物品，请重新打开背包。",
                    _ => "当前物品状态不满足操作条件，请重新确认物品数量及所在位置。"
                };
            return "丢弃失败：" + reason;
        }
    }

    private static async ValueTask ProjectItemLocksOnEntryAsync(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot assets,
        CancellationToken token)
    {
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var selected = account?.Selected;
        if (LocalItemLockRules.HasExpiredUnlock(account, assets, nowUnix))
        {
            var expireEffect = await context.Session.SubmitAsync(new LocalClient110ItemLockExpireCommand(nowUnix), token);
            if (expireEffect.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Projected } expireOutcome)
            {
                if (expireOutcome.Assets is { } updatedAssets)
                    assets = updatedAssets;
                foreach (var (list, slot) in expireOutcome.UnlockedItemSlots)
                {
                    await NoticeAsync(context, sequence, Client110ItemLockPackets.ItemUnlockNoticeOpcode,
                        Client110ItemLockPackets.ItemUnlockNotice(list, slot), token);
                }
            }
            selected = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        }

        var entries = new List<Client110ItemLockEntry>();
        foreach (var item in LocalItemRules.All(assets))
        {
            if (!item.Attributes.Locked)
                continue;
            byte state = item.Attributes.UnlockAt is { } at && at > nowUnix ? (byte)2 : (byte)1;
            uint unlockUnix = state == 2 ? (uint)Math.Clamp(item.Attributes.UnlockAt!.Value, 0L, uint.MaxValue) : 0u;
            entries.Add(new Client110ItemLockEntry(item.Location, item.Slot, state, unlockUnix));
        }

        if (selected is not null)
        {
            foreach (var special in selected.Gameplay.SpecialAssets.Items)
            {
                if (!special.Attributes.Locked)
                    continue;
                byte state = special.Attributes.UnlockAt is { } at && at > nowUnix ? (byte)2 : (byte)1;
                uint unlockUnix = state == 2 ? (uint)Math.Clamp(special.Attributes.UnlockAt!.Value, 0L, uint.MaxValue) : 0u;
                entries.Add(new Client110ItemLockEntry(special.Location, special.Slot, state, unlockUnix));
            }
        }

        if (entries.Count > 0)
        {
            await NoticeAsync(context, sequence, Client110ItemLockPackets.ItemLockListNoticeOpcode,
                Client110ItemLockPackets.ItemLockListNotice(entries), token);
        }
    }

    private sealed class ItemLockHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var op = packet.Opcode switch
            {
                Client110ItemLockPackets.ItemLockOpcode => LocalItemLockOperation.Lock,
                Client110ItemLockPackets.ItemUnlockOpcode => LocalItemLockOperation.Unlock,
                Client110ItemLockPackets.ItemUnlockCancelOpcode => LocalItemLockOperation.CancelUnlock,
                _ => throw new ProtocolException("Unsupported item lock opcode")
            };

            Client110ItemLockRequest req;
            try
            {
                req = Client110ItemLockPackets.ReadLockRequest(packet.Body);
            }
            catch (ProtocolException ex)
            {
                byte[] fail = op == LocalItemLockOperation.Unlock
                    ? Client110ItemLockPackets.UnlockRejected7(0x16)
                    : Client110ItemLockPackets.LockRejected3(0x16);
                await ReplyAsync(context, packet.Opcode, packet.Sequence, fail, token);
                return new("Client110ItemLockRejected", ex.Message);
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var effect = await context.Session.SubmitAsync(
                new LocalClient110ItemLockCommand(req.List, req.Slot, op, nowUnix), token);
            var outcome = effect.Outcome as LocalAssetsOutcome
                ?? throw new ProtocolException("Item lock owner omitted its outcome");
            if (outcome.Result == LocalAssetsStatus.LeaseLost)
                throw new ProtocolException("Item lock account owner is retired");

            bool accepted = outcome.Result == LocalAssetsStatus.Projected;
            if (!accepted)
            {
                byte[] fail = op switch
                {
                    LocalItemLockOperation.Unlock => Client110ItemLockPackets.UnlockRejected7(0x11),
                    LocalItemLockOperation.CancelUnlock => Client110ItemLockPackets.UnlockCancelRejected3(0x11),
                    _ => Client110ItemLockPackets.LockRejected3(0x11)
                };
                await ReplyAsync(context, packet.Opcode, packet.Sequence, fail, token);
                await context.RecordResultAsync("Client110ItemLockRejected", JsonSerializer.Serialize(new
                {
                    packet.Opcode,
                    Operation = op.ToString(),
                    req.List,
                    req.Slot,
                    outcome.Reason
                }));
                return new("Client110ItemLockRejected", outcome.Reason);
            }

            if (op == LocalItemLockOperation.Unlock && outcome.ItemImmediatelyUnlocked)
            {
                await NoticeAsync(context, packet.Sequence, Client110ItemLockPackets.ItemUnlockNoticeOpcode,
                    Client110ItemLockPackets.ItemUnlockNotice(req.List, req.Slot), token);
                await ReplyAsync(context, packet.Opcode, packet.Sequence,
                    Client110ItemLockPackets.UnlockAccepted8(req.List, req.Slot, (uint)Math.Clamp(nowUnix, 0L, uint.MaxValue)), token);
            }
            else
            {
                byte[] ack = op switch
                {
                    LocalItemLockOperation.Lock => Client110ItemLockPackets.LockAccepted4(req.List, req.Slot),
                    LocalItemLockOperation.Unlock => Client110ItemLockPackets.UnlockAccepted8(
                        req.List, req.Slot, (uint)Math.Clamp(outcome.ItemUnlockAt ?? nowUnix, 0L, uint.MaxValue)),
                    _ => Client110ItemLockPackets.UnlockCancelAccepted4(req.List, req.Slot)
                };
                await ReplyAsync(context, packet.Opcode, packet.Sequence, ack, token);
            }

            await context.RecordResultAsync("Client110ItemLockAccepted", JsonSerializer.Serialize(new
            {
                packet.Opcode,
                Operation = op.ToString(),
                req.List,
                req.Slot,
                outcome.ItemUnlockAt,
                outcome.ItemImmediatelyUnlocked
            }));
            return new("Client110ItemLockAccepted");
        }
    }

    private sealed class DropItem47Handler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Client110Bridge)
            {
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C47", unlockSpecialChannelQuests);
                await SettleExpiredItemLocksAsync(context, packet.Sequence, DateTimeOffset.UtcNow, token);
            }

            Client110DropItemRequest req;
            try
            {
                req = Client110ItemLockPackets.ReadDropItem(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await ReplyAsync(context, Client110ItemLockPackets.DropItemOpcode, packet.Sequence,
                    Client110ItemLockPackets.DropItemRejected3(0x11), token);
                return new("Client110DropItemRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var beforeAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            uint templateId = 0;
            if (req.List == 0 || (req.List == 7 && req.Slot is >= 216 and <= 271))
            {
                if (beforeAssets is not null)
                    templateId = LocalItemRules.All(beforeAssets)
                        .SingleOrDefault(r => r.Location == req.List && r.Slot == req.Slot)?.Template.TemplateId ?? 0u;
            }
            else if (req.List is 1 or 7 or 46)
            {
                templateId = beforeAccount?.Selected?.Gameplay.SpecialAssets.Items
                    .SingleOrDefault(r => r.Location == req.List && r.Slot == req.Slot)?.Template.TemplateId ?? 0u;
            }

            if (templateId == 0 || req.Count == 0)
            {
                await ReplyAsync(context, Client110ItemLockPackets.DropItemOpcode, packet.Sequence,
                    Client110ItemLockPackets.DropItemRejected3(0x11), token);
                await context.RecordResultAsync("Client110DropItemRejected", JsonSerializer.Serialize(new
                {
                    req.List,
                    req.Slot,
                    req.Count,
                    Reason = "Drop source is absent or unsupported container"
                }));
                return new("Client110DropItemRejected", "Drop source is absent");
            }

            var command = new LocalInventoryDiscardCommand(
                packet.Sequence, req.List, 0, 0, [new LocalInventoryDiscardLine(1, req.Slot, templateId, req.Count)])
            {
                AllowClient110Lists = true
            };
            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its drop result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await ReplyAsync(context, Client110ItemLockPackets.DropItemOpcode, packet.Sequence,
                    Client110ItemLockPackets.DropItemRejected3(0x11), token);
                await context.RecordResultAsync("Client110DropItemRejected", JsonSerializer.Serialize(new
                {
                    req.List,
                    req.Slot,
                    TemplateId = templateId,
                    req.Count,
                    outcome.Reason
                }));
                return new("Client110DropItemRejected", outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Drop result omitted its committed assets");
            await ReplyAsync(context, Client110ItemLockPackets.DropItemOpcode, packet.Sequence,
                Client110ItemLockPackets.DropItemAccepted8(req.List, req.Slot, req.Count), token);
            await ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
            if (outcome.Account.Selected is { } dropChar)
            {
                if (req.List == 7)
                    await ProjectPetBagAndCreatures110Async(context, packet.Sequence, dropChar, assets, token);
                else if (req.List == 1)
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode,
                        AvatarBagPacket110(dropChar.Gameplay.SpecialAssets), token);
                else if (req.List == 46)
                    await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode,
                        RuneBagPacket110(dropChar), token);
            }
            await context.RecordResultAsync("Client110DropItemAccepted", JsonSerializer.Serialize(new
            {
                req.List,
                req.Slot,
                TemplateId = templateId,
                req.Count
            }));
            return new("Client110DropItemAccepted");
        }
    }

    private sealed class UseLimitCube338Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110UseLimitCubeRequest? parsed = null;
            try
            {
                parsed = Client110ItemLockPackets.ReadUseLimitCube(packet.Body);
            }
            catch (ProtocolException) { }

            await ReplyAsync(context, Client110ItemLockPackets.UseLimitCubeOpcode, packet.Sequence,
                Client110ItemLockPackets.UseLimitCubeRejected3(0x16), token);
            await NoticeAsync(context, packet.Sequence, LocalServerNoticePackets.Opcode,
                LocalServerNoticePackets.Announcement("当前版本暂未开放该限次魔盒/装备转换功能。"), token);
            await context.RecordResultAsync("Client110UseLimitCubeRejected", JsonSerializer.Serialize(new
            {
                parsed?.SourceSlot,
                parsed?.SourceTemplateId,
                parsed?.TargetSlot,
                parsed?.Flag
            }));
            return new("Client110UseLimitCubeRejected", "Unsupported limit cube operation");
        }
    }

    private sealed class BagSortLockHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var (list, slot) = Client110AssetsPackets.ReadBagSortLock(packet.Body);
            var effect = await context.Session.SubmitAsync(
                new LocalClient110BagSortLockCommand(list, slot, packet.Opcode == Client110AssetsPackets.BagSortLockOpcode), token);
            var outcome = effect.Outcome as LocalAssetsOutcome
                ?? throw new ProtocolException("110CN bag sorting lock owner omitted its result");
            if (outcome.Result == LocalAssetsStatus.LeaseLost)
                throw new ProtocolException("110CN bag sorting lock account owner is retired");

            bool accepted = outcome.Result == LocalAssetsStatus.Projected;
            await ReplyAsync(context, packet.Opcode, packet.Sequence,
                Client110AssetsPackets.BagSortLockReply(list, slot, accepted), token);
            return new(accepted ? "Client110BagSortLockAccepted" : "Client110BagSortLockRejected", outcome.Reason);
        }
    }

    private sealed class SortHandler(ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SortRequest req;
            try { req = Client110AssetsPackets.ReadSortRequest(packet.Body); }
            catch (ProtocolException ex) when (packet.Body.Length != 0 && packet.Body[0] == LocalWeiyangAssetRules.OddInventory)
            {
                await ReplyAsync(context, packet.Opcode, packet.Sequence, Client110AssetsPackets.SortRejected(47), token);
                return new("Client110InventorySortRejected", ex.Message);
            }
            if (context.Client110Bridge && req.List == LocalWeiyangAssetRules.OddInventory)
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, "Town C20", unlockSpecialChannelQuests);
            var effect = await context.Session.SubmitAsync(
                new LocalClient110PermutationSortCommand(req.List, req.Category, [.. req.NewPositions]), token);

            LocalAssetsSnapshot? assets;
            LocalCharacter? character;
            if (effect.Outcome is LocalAssetsOutcome outcome)
            {
                if (outcome.Result == LocalAssetsStatus.LeaseLost)
                    throw new ProtocolException("110CN inventory sort account owner is retired");

                assets = outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                character = outcome.Account.Selected ?? context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;

                if (outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
                {
                    await ReplyAsync(context, Client110AssetsPackets.SortCommandOpcode, packet.Sequence,
                        Client110AssetsPackets.SortRejected(req.List == 0x31 ? 2u : req.List), token);
                    await context.RecordResultAsync("Client110InventorySort" + outcome.Result, JsonSerializer.Serialize(new
                    {
                        req.List,
                        req.Category,
                        Count = req.NewPositions.Length,
                        outcome.Reason,
                        ClientUI = "NOT_OBSERVED"
                    }));
                    return new("Client110InventorySort" + outcome.Result, outcome.Reason);
                }
            }
            else
            {
                assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                character = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            }

            byte[]? refresh = req.List switch
            {
                0 => assets is not null
                    ? OrdinaryBagPacket110(assets)
                    : Client110AssetsPackets.OrdinaryBag(0, 0, []),
                1 => character is not null
                    ? AvatarBagPacket110(character.Gameplay.SpecialAssets)
                    : null,
                2 => assets is not null
                    ? CargoPacket110(assets, 2)
                    : Client110AssetsPackets.Cargo(2, 8, []),
                0x31 => assets is not null
                    ? CargoPacket110(assets, 0x31)
                    : Client110AssetsPackets.Cargo(0x31, LocalCashCargoRules.Client110ExtendedOpeningCapacity, []),
                12 => assets is not null
                    ? CargoPacket110(assets, 12)
                    : Client110AssetsPackets.Cargo(12, 0, [], 0),
                46 => character is not null
                    ? RuneBagPacket110(character)
                    : null,
                47 => assets is not null
                    ? WeiyangOddBagPacket110(assets)
                    : Client110WeiyangPackets.Inventory(47, []),
                _ => null
            };

            if (req.List == 7 && character is not null && assets is not null)
                await ProjectPetBagAndCreatures110Async(context, packet.Sequence, character, assets, token);
            else if (refresh is not null)
            {
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, refresh, token);
                if (req.List == 46 && character is not null)
                    await NoticeAsync(context, packet.Sequence, 14, RuneWornPacket110(character), token);
            }

            uint ackList = req.List is 0 or 1 or 2 or 7 or 12 or 46 or 47 ? req.List : 2u;
            await ReplyAsync(context, Client110AssetsPackets.SortCommandOpcode, packet.Sequence,
                Client110AssetsPackets.SortAccepted(ackList), token);
            await context.RecordResultAsync("Client110InventorySortAccepted", JsonSerializer.Serialize(new
            {
                req.List,
                req.Category,
                Count = req.NewPositions.Length,
                HasSnapshot = assets is not null,
                Revision = assets?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));
            return new("Client110InventorySortAccepted", $"list={req.List}");
        }
    }

    private sealed class CooldownLayoutHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            // Other C2077 subtypes keep their previous observation-only behavior.
            if (!Client110PreferencePackets.TryReadCooldownLayout(packet.Body, out bool accountWide, out var fields))
                return new("Client110AuxiliaryObserved", $"opcode={packet.Opcode}");
            var effect = await context.Session.SubmitAsync(new LocalSaveCooldownLayoutCommand(accountWide, [.. fields]), token);
            if (effect.Outcome is not LocalEntryOutcome outcome || outcome.Status == LocalEntryStatus.LeaseLost)
                throw new ProtocolException("110CN cooldown layout owner unavailable");
            await ReplyAsync(context, packet.Opcode, packet.Sequence, outcome.Status == LocalEntryStatus.OptionsSaved
                ? Client110PreferencePackets.CooldownLayoutAccepted(accountWide, fields) : [0], token);
            return new("Client110CooldownLayout" + outcome.Status);
        }
    }

    private sealed class CommandLocksHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte[] flags1024 = Client110SkillsMailPackets.ReadCommandLockSave(packet.Body);
            var result = await context.Session.SubmitAsync(new LocalSkillCommandLockCommand(ImmutableArray.Create(flags1024)), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill command lock executor returned an unexpected result");
            await context.RecordResultAsync("Client110SkillCommandLocks" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            if (outcome.Result is LocalGameplayStatus.SkillCommandLocked or LocalGameplayStatus.Unchanged)
            {
                await NoticeAsync(context, packet.Sequence, Client110SkillsMailPackets.CommandLockNoticeOpcode,
                    Client110SkillsMailPackets.CommandLockNotice(flags1024), token);
                await ReplyAsync(context, Client110SkillsMailPackets.CommandLockSaveOpcode, packet.Sequence, [1], token);
            }
            else
            {
                await ReplyAsync(context, Client110SkillsMailPackets.CommandLockSaveOpcode, packet.Sequence,
                    Client110EntryPackets.Failure(outcome.Error), token);
            }

            return new("Client110SkillCommandLocks" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class SkillAdditionalDataHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte[] data20 = Client110SkillsMailPackets.ReadSkillAdditionalData(packet.Body);
            var result = await context.Session.SubmitAsync(new LocalSkillAdditionalDataCommand(ImmutableArray.Create(data20)), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill additional data executor returned an unexpected result");
            await context.RecordResultAsync("Client110SkillAdditionalData" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            // Native C1904 has expects_ack == 0; do not send a synthetic ACK.
            return new("Client110SkillAdditionalData" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class CommandSaveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var entries = LocalSkillsPackets.ReadCommands(packet.Body);
            var updates = entries.Select(e => new LocalSkillCommandUpdate(e.Id, e.Keys.ToImmutableArray())).ToImmutableArray();
            var result = await context.Session.SubmitAsync(new LocalSkillCommandSaveCommand(updates), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill command executor returned an unexpected result");
            await context.RecordResultAsync("Client110SkillCommands" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            bool accepted = outcome.Result is LocalGameplayStatus.SkillCommandsSaved or LocalGameplayStatus.Unchanged;
            byte[] reply = accepted
                ? Client110SkillsMailPackets.ManualCommandAccepted()
                : Client110SkillsMailPackets.ManualCommandRejected(outcome.Error);
            await ReplyAsync(context, Client110SkillsMailPackets.ManualCommandSaveOpcode, packet.Sequence, reply, token);
            return new("Client110SkillCommands" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class CommandAllDefaultHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SkillsMailPackets.ReadManualCommandAllDefault(packet.Body);
            var result = await context.Session.SubmitAsync(
                new LocalSkillCommandSaveCommand(ImmutableArray<LocalSkillCommandUpdate>.Empty), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill command reset executor returned an unexpected result");
            await context.RecordResultAsync("Client110SkillCommandReset" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            bool accepted = outcome.Result is LocalGameplayStatus.SkillCommandsSaved or LocalGameplayStatus.Unchanged;
            byte[] reply = accepted
                ? Client110SkillsMailPackets.ManualCommandAllDefaultAccepted()
                : Client110SkillsMailPackets.ManualCommandAllDefaultRejected(outcome.Error);
            await ReplyAsync(context, Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, packet.Sequence, reply, token);
            return new("Client110SkillCommandReset" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class QuickSlotSortHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var dto = LocalSkillQuickSlotSortPackets.Read(packet.Body);
            var result = await context.Session.SubmitAsync(new LocalSkillQuickSlotSortCommand(dto.Parameter, dto.Context), token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill quick-slot executor returned an unexpected result");
            await context.RecordResultAsync("Client110SkillQuickSlotSort" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                dto.Parameter,
                dto.Context,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            if (outcome.Account.Selected is { Gameplay.Initialized: true } character)
                await LocalSkillsModule.ProjectAsync(context, packet.Sequence, character, token);

            bool accepted = outcome.Result is LocalGameplayStatus.Slotted or LocalGameplayStatus.Unchanged;
            await ReplyAsync(context, 778, packet.Sequence,
                accepted ? LocalSkillQuickSlotSortPackets.Accepted() : LocalSkillQuickSlotSortPackets.Rejected(), token);
            return new("Client110SkillQuickSlotSort" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class SkillHandler(ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            SessionCommand command;
            byte tree = 0, source = 0, destination = 0, resetAction = 0;
            if (packet.Opcode == 260)
            {
                var dto = LocalSkillStylePackets.ReadSwitch(packet.Body);
                command = new LocalSkillStyleSwitchCommand(dto.Current);
            }
            else if (packet.Opcode == 29)
            {
                var dto = LocalSkillsPackets.ReadTraining(packet.Body);
                command = new LocalSkillTrainCommand(new(dto.Tree, dto.Mode,
                    dto.Entries.Select(r => new LocalSkillTrainingEntry(r.Id, r.Levels, r.Refund)).ToImmutableArray()));
            }
            else if (packet.Opcode == 483)
            {
                var dto = LocalSkillsPackets.ReadReset(packet.Body);
                tree = dto.Tree;
                resetAction = dto.Action;
                command = new LocalSkillResetCommand(tree, resetAction);
            }
            else
            {
                var dto = LocalSkillsPackets.ReadSlot(packet.Body);
                (tree, source, destination) = dto;
                command = new LocalSkillSlotCommand(tree, source, destination, dto.ContextIndex, dto.Mode);
            }

            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalGameplayOutcome
                ?? throw new ProtocolException("Skill executor returned an unexpected result");
            await context.RecordResultAsync("Client110Skills" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Error = outcome.FailureError,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                Job = outcome.Account.Selected?.Job,
                GrowType = outcome.Account.Selected?.Gameplay.Progression.GrowType,
                TrainingRequest = (command as LocalSkillTrainCommand)?.Request,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");

            if (packet.Opcode == 260)
            {
                bool switched = outcome.Result == LocalGameplayStatus.SkillStyleSwitched;
                if (switched)
                    await ProjectSkillsAsync(context, packet.Sequence, outcome.Account.Selected!, token);
                await ReplyAsync(context, 260, packet.Sequence,
                    switched
                        ? LocalSkillStylePackets.Accepted(LocalSkillStyles.NativeIndex(outcome.Account.Selected!.Gameplay))
                        : LocalSkillsPackets.Rejected(outcome.Error),
                    token);
                return new("Client110Skills" + outcome.Result, outcome.Reason);
            }

            if (packet.Opcode == 483 && outcome.Account.Selected is { Gameplay.Initialized: true } resetCharacter)
            {
                await ProjectSkillsAsync(context, packet.Sequence, resetCharacter, token);
                byte[] resetReply = outcome.Result is LocalGameplayStatus.SkillsReset or LocalGameplayStatus.Unchanged
                    ? LocalSkillsPackets.ResetAccepted(tree, resetAction is 1 or 3)
                    : LocalSkillsPackets.Rejected(outcome.Error);
                await ReplyAsync(context, 483, packet.Sequence, resetReply, token);
                return new("Client110Skills" + outcome.Result, outcome.Reason);
            }

            byte[] body = outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure
                ? LocalSkillsPackets.Rejected(outcome.Error)
                : packet.Opcode == 28
                    ? LocalSkillsPackets.SlotAccepted(tree, source, destination)
                    : outcome.Training is { } training
                        ? LocalSkillsPackets.TrainingAccepted(training.Tree, training.Sp, training.Tp,
                            LocalSkillsModule.OrderRows(training.Changed, outcome.Account.Selected?.Job ?? 0, context.SkillCatalog), training.Mode)
                        : throw new ProtocolException("Skill outcome omitted the committed training projection");

            await ReplyAsync(context, packet.Opcode, packet.Sequence, body, token);

            if (outcome.Result == LocalGameplayStatus.Learned)
            {
                if (outcome.Account.Selected!.Job != LocalSkillCombinations.Job)
                    await LocalSkillsModule.ProjectAsync(context, packet.Sequence, outcome.Account.Selected!, token);
                if (!context.Client110Bridge && quests is not null && LocalQuestDuelTraining.IsKnown(outcome.QuestId) && outcome.Assets is { } assets)
                {
                    foreach (var projection in LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!, assets, quests))
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, projection.Opcode,
                            packet.Sequence, projection.Body, compressed: projection.Opcode == 356), token);
                    }
                    var definition = quests.Get(outcome.QuestId) ?? throw new ProtocolException("Training quest definition is unavailable");
                    uint remaining = LocalQuestsRules.Remaining(outcome.Account.Selected!, assets, definition, quests);
                    await ReplyAsync(context, 33, packet.Sequence, LocalQuestsPackets.Triggered(outcome.QuestId, remaining), token);
                }
            }

            return new("Client110Skills" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class OpenMailboxHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte tab;
            try
            {
                tab = Client110SkillsMailPackets.ReadOpenMailbox(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await context.RecordResultAsync("Client110MailboxRejected", JsonSerializer.Serialize(new
                {
                    Opcode = Client110SkillsMailPackets.OpenMailboxOpcode,
                    Reason = ex.Message,
                    ClientUI = "NOT_OBSERVED"
                }));
                await ReplyAsync(context, Client110SkillsMailPackets.OpenMailboxOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(4), token);
                return new("Client110MailboxRejected", ex.Message);
            }

            var result = await context.Session.SubmitAsync(new LocalMailReadCommand(), token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its result");
            await context.RecordResultAsync("Client110Mailbox" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = Client110SkillsMailPackets.OpenMailboxOpcode,
                Tab = tab,
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await ReplyAsync(context, Client110SkillsMailPackets.OpenMailboxOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(outcome.Error), token);
                return new("Client110Mailbox" + outcome.Result, outcome.Reason);
            }

            if (tab != 0)
            {
                await ReplyAsync(context, Client110SkillsMailPackets.OpenMailboxOpcode, packet.Sequence,
                    Client110SkillsMailPackets.OpenMailboxAccepted(tab, notLoaded: 0), token);
                // 110CN tab=1 (FedEx/快递邮包) has its own manager (0x144af1ce0) fed by N2345 (0x144004e80).
                // Never emit an empty N97 here, or ordinary mailbox tab=0 (0x144af1e30) gets wiped!
                await NoticeAsync(context, packet.Sequence, Client110SkillsMailPackets.FedExMailListNoticeOpcode,
                    Client110SkillsMailPackets.EmptyFedExMailList(), token);
                return new("Client110Mailbox" + outcome.Result);
            }

            var page = LocalMailboxRules.Project(outcome.Account.Selected!.Gameplay.Mailbox);
            ushort notLoaded = checked((ushort)Math.Min(short.MaxValue, page.NotLoaded));
            await ReplyAsync(context, Client110SkillsMailPackets.OpenMailboxOpcode, packet.Sequence,
                Client110SkillsMailPackets.OpenMailboxAccepted(tab, notLoaded), token);
            await ProjectMailbox110Async(context, packet.Sequence, outcome.Account, token, opening: true);
            return new("Client110Mailbox" + outcome.Result);
        }
    }

    private sealed class ReceiveMailHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110ReceiveMailRequest req;
            try
            {
                req = Client110SkillsMailPackets.ReadReceiveMail(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await context.RecordResultAsync("Client110MailClaimRejected", JsonSerializer.Serialize(new
                {
                    Opcode = Client110SkillsMailPackets.ReceiveMailOpcode,
                    Reason = ex.Message,
                    ClientUI = "NOT_OBSERVED"
                }));
                await ReplyAsync(context, Client110SkillsMailPackets.ReceiveMailOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(4), token);
                return new("Client110MailClaimRejected", ex.Message);
            }

            var result = await context.Session.SubmitAsync(
                new LocalMailClaimCommand(packet.Sequence, req.ClaimIds.ToImmutableArray()), token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its result");
            await context.RecordResultAsync("Client110MailClaim" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = Client110SkillsMailPackets.ReceiveMailOpcode,
                req.Tab,
                Count = req.ClaimIds.Length,
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await ReplyAsync(context, Client110SkillsMailPackets.ReceiveMailOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(outcome.Error), token);
                return new("Client110MailClaim" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Commerce result omitted its committed assets");
            if (outcome.Claims.IsDefaultOrEmpty)
                throw new ProtocolException("Commerce mail claim omitted its committed claims");

            var beforeAssets = outcome.MailClaimBeforeAssets;
            var claimed = outcome.Claims.Select(c => (MailId: c.Mail, ClaimId: c.Claim)).ToArray();
            await ReplyAsync(context, Client110SkillsMailPackets.ReceiveMailOpcode, packet.Sequence,
                Client110SkillsMailPackets.ReceiveMailAccepted(req.Tab, claimed), token);
            await ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectWeiyangInventoryChanges110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectPetConsumableChange110Async(context, packet.Sequence, outcome.Account.Selected!, beforeAssets, assets, token);
            await ProjectMedalInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            await ProjectMailbox110Async(context, packet.Sequence, outcome.Account, token);
            if (outcome.PremiumChanged)
                await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            return new("Client110MailClaim" + outcome.Result);
        }
    }

    private sealed class FedExMailStateChangeHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            // Native C2086 (ENUM_CMDPACKET_CHANGE_FEDEX_STATUS, DNF.exe 0x144afdfa0 / ACK2086 0x143f74a20):
            // Same wire layout as C134/ACK134. FedEx mailbox is currently empty; validate wire and return safe error 22.
            try
            {
                _ = LocalCommercePackets.ReadMail(packet.Body, withState: true);
            }
            catch (ProtocolException ex)
            {
                await context.RecordResultAsync("Client110FedExMailChangeRejected", JsonSerializer.Serialize(new
                {
                    Opcode = Client110SkillsMailPackets.FedExMailStateChangeOpcode,
                    Reason = ex.Message,
                    ClientUI = "NOT_OBSERVED"
                }));
                await ReplyAsync(context, Client110SkillsMailPackets.FedExMailStateChangeOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(22), token);
                return new("Client110FedExMailChangeRejected", ex.Message);
            }

            await ReplyAsync(context, Client110SkillsMailPackets.FedExMailStateChangeOpcode, packet.Sequence,
                LocalCommercePackets.Rejected(22), token);
            await NoticeAsync(context, packet.Sequence, Client110SkillsMailPackets.FedExMailListNoticeOpcode,
                Client110SkillsMailPackets.EmptyFedExMailList(), token);
            return new("Client110FedExMailChangeRejected", "FedEx mailbox is empty");
        }
    }

    private sealed class MailStateChangeHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalMailRequest change;
            try
            {
                change = LocalCommercePackets.ReadMail(packet.Body, withState: true);
            }
            catch (ProtocolException ex)
            {
                await context.RecordResultAsync("Client110MailChangeRejected", JsonSerializer.Serialize(new
                {
                    Opcode = Client110SkillsMailPackets.MailStateChangeOpcode,
                    Reason = ex.Message,
                    ClientUI = "NOT_OBSERVED"
                }));
                await ReplyAsync(context, Client110SkillsMailPackets.MailStateChangeOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(4), token);
                return new("Client110MailChangeRejected", ex.Message);
            }

            var result = await context.Session.SubmitAsync(
                new LocalMailChangeCommand(packet.Sequence, change.Ids.ToImmutableArray(), change.State), token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its result");
            await context.RecordResultAsync("Client110MailChange" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = Client110SkillsMailPackets.MailStateChangeOpcode,
                change.State,
                Count = change.Ids.Length,
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                ClientUI = "NOT_OBSERVED"
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await ReplyAsync(context, Client110SkillsMailPackets.MailStateChangeOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(outcome.Error), token);
                return new("Client110MailChange" + outcome.Result, outcome.Reason);
            }

            await ReplyAsync(context, Client110SkillsMailPackets.MailStateChangeOpcode, packet.Sequence,
                LocalCommercePackets.MailChanged(change.Ids, change.State), token);
            await ProjectMailbox110Async(context, packet.Sequence, outcome.Account, token);
            return new("Client110MailChange" + outcome.Result);
        }
    }

    private sealed class RecipientLookupHandler(byte mailServerGroup) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalPlayerMailRecipientCommand command;
            try
            {
                var query = ReadRecipientQuery(packet.Body);
                if (query.RecipientServer != 0 && query.RecipientServer != mailServerGroup)
                    throw new ProtocolException("Player mail recipient server is not hosted here");
                command = new LocalPlayerMailRecipientCommand(packet.Sequence, query.Name);
            }
            catch (ProtocolException ex)
            {
                await RecordPlayerMailAsync(context, Client110SkillsMailPackets.RecipientLookupOpcode, "Rejected", ex.Message, LocalPlayerMailError.Invalid);
                await ReplyAsync(context, Client110SkillsMailPackets.RecipientLookupOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(PlayerMailErrorCode(LocalPlayerMailError.Invalid, Client110SkillsMailPackets.RecipientLookupOpcode)), token);
                return new("Client110PlayerMailRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalPlayerMailOutcome
                ?? throw new ProtocolException("Player mail owner omitted its result");
            await RecordPlayerMailAsync(context, Client110SkillsMailPackets.RecipientLookupOpcode, outcome.Result.ToString(), outcome.Reason, outcome.Error);

            if (outcome.Result == LocalPlayerMailStatus.LeaseLost)
                throw new ProtocolException("Player mail account owner is retired");

            if (outcome.Result is LocalPlayerMailStatus.Rejected or LocalPlayerMailStatus.PersistenceFailure)
            {
                await ReplyAsync(context, Client110SkillsMailPackets.RecipientLookupOpcode, packet.Sequence,
                    LocalCommercePackets.Rejected(PlayerMailErrorCode(outcome.Error, Client110SkillsMailPackets.RecipientLookupOpcode)), token);
                return new("Client110PlayerMail" + outcome.Result, outcome.Reason);
            }

            var recipient = outcome.Recipient
                ?? throw new ProtocolException("Player mail recipient query omitted its admitted character");
            await ReplyAsync(context, Client110SkillsMailPackets.RecipientLookupOpcode, packet.Sequence,
                Client110SkillsMailPackets.RecipientFound(
                    recipient.Name, mailServerGroup, recipient.Level, recipient.Job, recipient.Gameplay.Progression.GrowType),
                token);
            return new("Client110PlayerMail" + outcome.Result);
        }
    }

    private sealed class SendPlayerMailHandler(byte mailServerGroup) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort opcode = packet.Opcode;
            LocalPlayerMailSendCommand command;
            try
            {
                var send = ReadPlayerMailSend(opcode, packet.Body);
                if (send.RecipientServer != 0 && send.RecipientServer != mailServerGroup)
                    throw new ProtocolException("Player mail recipient server is not hosted here");
                command = new LocalPlayerMailSendCommand(
                    packet.Sequence,
                    send.Recipient,
                    send.Gold,
                    send.Attachments.Select(a => new LocalPlayerMailAttachmentInput(a.Space, a.Slot, a.TemplateId, a.Count)).ToImmutableArray(),
                    send.Body,
                    send.SpecialRecipient);
            }
            catch (ProtocolException ex)
            {
                await RecordPlayerMailAsync(context, opcode, "Rejected", ex.Message, LocalPlayerMailError.Invalid);
                await ReplyAsync(context, opcode, packet.Sequence,
                    LocalCommercePackets.Rejected(PlayerMailErrorCode(LocalPlayerMailError.Invalid, opcode)), token);
                return new("Client110PlayerMailRejected", ex.Message);
            }

            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalPlayerMailOutcome
                ?? throw new ProtocolException("Player mail owner omitted its result");
            await RecordPlayerMailAsync(context, opcode, outcome.Result.ToString(), outcome.Reason, outcome.Error);

            if (outcome.Result == LocalPlayerMailStatus.LeaseLost)
                throw new ProtocolException("Player mail account owner is retired");

            if (outcome.Result is LocalPlayerMailStatus.Rejected or LocalPlayerMailStatus.PersistenceFailure)
            {
                await ReplyAsync(context, opcode, packet.Sequence,
                    LocalCommercePackets.Rejected(PlayerMailErrorCode(outcome.Error, opcode)), token);
                if (outcome.Error == LocalPlayerMailError.MailboxFull)
                {
                    await NoticeAsync(context, packet.Sequence, LocalServerNoticePackets.Opcode,
                        LocalServerNoticePackets.Announcement("对方邮箱已满，无法发送邮件。"), token);
                }
                return new("Client110PlayerMail" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Player mail send omitted its committed sender assets");
            await ReplyAsync(context, opcode, packet.Sequence, LocalPlayerMailPackets.Accepted(), token);
            if (outcome.Result == LocalPlayerMailStatus.Replayed)
            {
                // The prior ACK may have been lost. Reassert only the debited wallet and attachment slots.
                var slots = command.Attachments.Where(a => a.SourceLocation(context.Client110Bridge) == 0)
                    .Select(a => a.Slot).ToHashSet();
                var remaining = LocalItemRules.All(assets).Where(row => row.Location == 0 && slots.Contains(row.Slot))
                    .Select(LocalAssetsModule.ItemView).ToArray();
                var cleared = slots.Except(remaining.Select(row => row.Slot)).ToArray();
                await NoticeAsync(context, packet.Sequence, 14,
                    Client110WeiyangPackets.OrdinaryBagDelta(checked((uint)assets.Gold), remaining, cleared), token);
            }
            else
            {
                await ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, assets, token);
            }
            if (command.Attachments.Any(a => a.Space == LocalWeiyangAssetRules.OddInventory))
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, WeiyangOddBagPacket110(assets), token);
            if (command.Attachments.Any(a => a.Space == LocalWeiyangAssetRules.CompassInventory))
                await NoticeAsync(context, packet.Sequence, Client110EntryPackets.CargoNoticeOpcode, WeiyangCompassBagPacket110(assets), token);
            return new("Client110PlayerMail" + outcome.Result);
        }
    }

    internal static async ValueTask ProjectMailbox110Async(
        RouteContext context, ushort sequence, LocalAccountSnapshot account, CancellationToken token, bool opening = false, bool reset = false)
    {
        var effect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(opening, reset), token);
        if (effect.Outcome is LocalMailAlarmOutcome alarmOutcome)
        {
            if (alarmOutcome.Plan is not { } plan || alarmOutcome.Account is not { Selected: { } character } currentAccount)
                throw new ProtocolException("Mailbox projection lost its notification owner");
            if (account.Selected is not { } prior || plan.Next.Owner != account.OwnerGuid || plan.Next.Epoch != account.Epoch
                || plan.Next.CharacterId != prior.Id || plan.Next.Owner != currentAccount.OwnerGuid || plan.Next.Epoch != currentAccount.Epoch
                || plan.Next.CharacterId != character.Id || plan.Revision != character.Revision)
                throw new ProtocolException("Mailbox projection differs from its current notification owner");

            var page = LocalMailboxRules.Project(character.Gameplay.Mailbox);
            if (plan.UnreadStamp != page.UnreadStamp || !plan.Next.ObservedUnread.SetEquals(page.UnreadIds))
                throw new ProtocolException("Mailbox projection differs from its frozen notification plan");

            var pages = Client110SkillsMailPackets.MailboxPages(BuildMailViews(page), page.NotLoaded);
            byte[]? alarm = plan.Count is { } count ? LocalMailPackets.AlarmCount(count) : null;
            foreach (var body in pages)
                await NoticeAsync(context, sequence, Client110SkillsMailPackets.MailListNoticeOpcode, body, token);
            if (alarm is not null)
                await NoticeAsync(context, sequence, 99, alarm, token);
            await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
            return;
        }

        var directPage = LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox);
        var directPages = Client110SkillsMailPackets.MailboxPages(BuildMailViews(directPage), directPage.NotLoaded);
        foreach (var body in directPages)
            await NoticeAsync(context, sequence, Client110SkillsMailPackets.MailListNoticeOpcode, body, token);
        if (reset && directPage.Unread > 0)
            await NoticeAsync(context, sequence, 99, LocalMailPackets.AlarmCount(directPage.Unread), token);
    }

    private static LocalMailView[] BuildMailViews(LocalMailboxPage page)
        => page.Mails.Select(m => new LocalMailView(
            m.MailId, m.Sender, m.Body, m.Gold, m.Created,
            m.Attachments.Select(a =>
            {
                var bagView = LocalAssetsModule.ItemView(a.Asset);
                return new LocalMailAttachmentView(
                    a.ClaimId,
                    LocalEquipmentSelectionPackets.CommerceView(bagView with
                    {
                        CountOrQuality = a.Asset.Template.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass
                            ? a.Asset.Count
                            : a.Asset.Attributes.QualitySeed
                    }),
                    a.Claimed)
                {
                    Odd = a.Asset.Template.Kind switch
                    {
                        LocalItemKind.WeiyangOdd => LocalWeiyangProjection.OddRow(a.Asset),
                        LocalItemKind.WeiyangCompass => LocalWeiyangProjection.CompassRow(a.Asset),
                        _ => null
                    },
                    Client110Extension = bagView.Client110Extension
                };
            }).ToArray(),
            m.Read, m.Saved, m.Deleted, m.GoldClaimed)).ToArray();

    internal static (ushort Opcode, byte[] Body)[] BuildOrdinaryBagChangePackets110(
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (before is null
            || before.Owner != after.Owner
            || before.Epoch != after.Epoch
            || before.CharacterId != after.CharacterId
            || before.BagExpansion != after.BagExpansion
            || before.Revision > after.Revision
            || before.AccountRevision > after.AccountRevision)
        {
            return [(Client110EntryPackets.CargoNoticeOpcode, OrdinaryBagPacket110(after))];
        }

        var oldMap = LocalItemRules.All(before)
            .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
            .ToDictionary(row => row.Slot);
        var newMap = LocalItemRules.All(after)
            .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
            .ToDictionary(row => row.Slot);

        var replacedSlots = new List<ushort>();
        var updatedViews = new List<LocalBagItemView>();
        foreach (var (slot, next) in newMap.OrderBy(pair => pair.Key))
        {
            if (!oldMap.TryGetValue(slot, out var old))
            {
                updatedViews.Add(LocalAssetsModule.ItemView(next));
            }
            else if (!LocalItemRules.Same(old, next))
            {
                if (old.InstanceId != next.InstanceId || old.Template.TemplateId != next.Template.TemplateId)
                    replacedSlots.Add(slot);
                updatedViews.Add(LocalAssetsModule.ItemView(next));
            }
        }

        var clearedSlots = oldMap.Keys.Where(slot => !newMap.ContainsKey(slot)).Order().ToArray();
        uint? gold = before.Gold == after.Gold ? null : checked((uint)after.Gold);
        uint? coin = before.Coin == after.Coin ? null : checked((uint)after.Coin);

        if (replacedSlots.Count == 0 && updatedViews.Count == 0 && clearedSlots.Length == 0 && !gold.HasValue && !coin.HasValue)
            return [];

        var frames = new List<(ushort Opcode, byte[] Body)>(2);
        if (replacedSlots.Count > 0)
            frames.Add((14, Client110WeiyangPackets.OrdinaryBagDelta(null, [], replacedSlots)));

        frames.Add((14, Client110WeiyangPackets.OrdinaryBagDelta(gold, updatedViews, clearedSlots, coin)));
        return frames.ToArray();
    }

    internal static async ValueTask ProjectOrdinaryBagChange110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token)
    {
        foreach (var (opcode, body) in BuildOrdinaryBagChangePackets110(before, after))
            await NoticeAsync(context, sequence, opcode, body, token);
    }

    internal static async ValueTask ProjectOrdinaryBagDeltaAndFull110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(after);
        bool emittedFull = false;
        if (before is not null)
        {
            foreach (var (opcode, body) in BuildOrdinaryBagChangePackets110(before, after))
            {
                await NoticeAsync(context, sequence, opcode, body, token);
                if (opcode == Client110EntryPackets.CargoNoticeOpcode && body.Length > 0 && body[0] == 0)
                    emittedFull = true;
            }
        }
        if (!emittedFull)
            await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode, OrdinaryBagPacket110(after), token);
    }

    internal static byte[]? BuildAccountMaterialInventoryChangePacket110(
        LocalAssetsSnapshot? before,LocalAssetsSnapshot after,LocalAradAccountState? arad=null,bool force=false)
    {
        bool hasMaterials=after.Items.Any(r=>r.Template.AccountMaterialInventory)
            ||before?.Items.Any(r=>r.Template.AccountMaterialInventory)==true;
        if(!hasMaterials||!force&&!LocationRowsChanged(before,after,LocalAccountMaterialInventory.Location))return null;
        return LocalFateModule.CollectionPacket(after,arad,client110:true);
    }

    internal static byte[]? BuildCommonInventoryChangePacket110(
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(after);
        var afterRows = LocalItemRules.All(after)
            .Where(row => row.Location == LocalItemRules.CommonInventoryLocation)
            .OrderBy(row => row.Slot)
            .ToArray();

        if (!force)
        {
            if (before is not null && before.Owner == after.Owner && before.Epoch == after.Epoch)
            {
                var beforeRows = LocalItemRules.All(before)
                    .Where(row => row.Location == LocalItemRules.CommonInventoryLocation)
                    .OrderBy(row => row.Slot)
                    .ToArray();
                if (beforeRows.Length == afterRows.Length)
                {
                    bool identical = true;
                    for (int i = 0; i < beforeRows.Length; i++)
                    {
                        if (!LocalItemRules.Same(beforeRows[i], afterRows[i]))
                        {
                            identical = false;
                            break;
                        }
                    }
                    if (identical)
                        return null;
                }
            }
            else if (afterRows.Length == 0)
            {
                return null;
            }
        }

        var views = afterRows.Select(LocalAssetsModule.ItemView).ToArray();
        return Client110FestivalItemsPackets.CommonInventory45_188(views);
    }

    internal static async ValueTask ProjectCommonInventoryChange110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token,
        bool force = false)
    {
        if(BuildAccountMaterialInventoryChangePacket110(before,after,context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Adventure.Arad,force) is {} accountMaterials)
            await NoticeAsync(context,sequence,Client110EntryPackets.CargoNoticeOpcode,accountMaterials,token);
        if (BuildCommonInventoryChangePacket110(before, after, force) is { } body)
            await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode, body, token);
    }

    private static bool LocationRowsChanged(LocalAssetsSnapshot? before, LocalAssetsSnapshot after, byte location)
    {
        var afterRows = LocalItemRules.All(after)
            .Where(row => row.Location == location)
            .OrderBy(row => row.Slot)
            .ToArray();
        if (before is null || before.Owner != after.Owner || before.Epoch != after.Epoch || before.CharacterId != after.CharacterId)
            return afterRows.Length > 0;
        var beforeRows = LocalItemRules.All(before)
            .Where(row => row.Location == location)
            .OrderBy(row => row.Slot)
            .ToArray();
        if (beforeRows.Length != afterRows.Length)
            return true;
        for (int i = 0; i < beforeRows.Length; i++)
        {
            if (!LocalItemRules.Same(beforeRows[i], afterRows[i]))
                return true;
        }
        return false;
    }

    internal static async ValueTask ProjectPetConsumableChange110Async(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token)
    {
        if (LocationRowsChanged(before, after, LocalItemRules.PetConsumableLocation))
            await ProjectPetBagAndCreatures110Async(context, sequence, character, after, token);
    }

    internal static async ValueTask ProjectMedalInventoryChange110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token)
    {
        if (!LocationRowsChanged(before, after, LocalMedalInventory.Location))
            return;
        var views = BuildBagViews(after, LocalMedalInventory.Location);
        await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode,
            Client110AssetsPackets.MedalInventory188(views), token);
    }

    internal static byte[]? BuildAccountCargoChangePacket110(
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (after.AccountCargoCapacity == 0)
            return null;
        var afterRows = LocalItemRules.All(after)
            .Where(row => row.Location == 12)
            .OrderBy(row => row.Slot)
            .ToArray();

        if (!force)
        {
            if (before is not null && before.Owner == after.Owner && before.Epoch == after.Epoch)
            {
                if (before.AccountCargoCapacity == after.AccountCargoCapacity
                    && before.AccountCargoGold == after.AccountCargoGold)
                {
                    var beforeRows = LocalItemRules.All(before)
                        .Where(row => row.Location == 12)
                        .OrderBy(row => row.Slot)
                        .ToArray();
                    if (beforeRows.Length == afterRows.Length)
                    {
                        bool identical = true;
                        for (int i = 0; i < beforeRows.Length; i++)
                        {
                            if (!LocalItemRules.Same(beforeRows[i], afterRows[i]))
                            {
                                identical = false;
                                break;
                            }
                        }
                        if (identical)
                            return null;
                    }
                }
            }
            else if (afterRows.Length == 0)
            {
                return null;
            }
        }

        return CargoPacket110(after, 12);
    }

    internal static byte[]? BuildCargoChangePacket110(
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        byte list,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (list == 12)
            return BuildAccountCargoChangePacket110(before, after, force);
        if (list is not (2 or LocalItemRules.ExtendedPersonalCargoLocation))
            return null;
        if (list == 2 && after.PersonalCargoCapacity == 0)
            return null;

        var afterRows = LocalItemRules.All(after)
            .Where(row => row.Location == list)
            .OrderBy(row => row.Slot)
            .ToArray();

        if (!force)
        {
            if (before is not null && before.Owner == after.Owner && before.Epoch == after.Epoch
                && before.CharacterId == after.CharacterId)
            {
                bool sameCap = (list != 2 || before.PersonalCargoCapacity == after.PersonalCargoCapacity)
                    && (list != LocalItemRules.ExtendedPersonalCargoLocation || before.ExtendedPersonalCargoCapacity == after.ExtendedPersonalCargoCapacity);
                if (sameCap)
                {
                    var beforeRows = LocalItemRules.All(before)
                        .Where(row => row.Location == list)
                        .OrderBy(row => row.Slot)
                        .ToArray();
                    if (beforeRows.Length == afterRows.Length)
                    {
                        bool identical = true;
                        for (int i = 0; i < beforeRows.Length; i++)
                        {
                            if (!LocalItemRules.Same(beforeRows[i], afterRows[i]))
                            {
                                identical = false;
                                break;
                            }
                        }
                        if (identical)
                            return null;
                    }
                }
            }
            else if (afterRows.Length == 0)
            {
                return null;
            }
        }

        return CargoPacket110(after, list);
    }

    internal static async ValueTask ProjectAccountCargoChange110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token,
        bool force = false)
    {
        if (BuildAccountCargoChangePacket110(before, after, force) is { } body)
            await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode, body, token);
    }

    internal static (ushort Opcode, byte[] Body)[] BuildWeiyangInventoryChangePackets110(
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(after);
        bool fullSnapshot = before is null
            || before.Owner != after.Owner
            || before.Epoch != after.Epoch
            || before.CharacterId != after.CharacterId;

        var frames = new List<(ushort Opcode, byte[] Body)>(4);
        foreach (byte list in new[] { LocalWeiyangAssetRules.OddInventory, LocalWeiyangAssetRules.CompassInventory })
        {
            bool isOdd = list == LocalWeiyangAssetRules.OddInventory;
            var newMap = after.Items
                .Where(row => row.Location == list)
                .ToDictionary(row => row.Slot);

            if (fullSnapshot)
            {
                if (newMap.Count > 0)
                {
                    frames.Add((Client110EntryPackets.CargoNoticeOpcode,
                        isOdd ? WeiyangOddBagPacket110(after) : WeiyangCompassBagPacket110(after)));
                }
                continue;
            }

            var oldMap = before!.Items
                .Where(row => row.Location == list)
                .ToDictionary(row => row.Slot);

            var clearedSlots = oldMap.Keys
                .Where(slot => !newMap.ContainsKey(slot))
                .Order()
                .ToArray();
            var updatedRows = newMap.Values
                .Where(next => !oldMap.TryGetValue(next.Slot, out var old) || !LocalItemRules.Same(old, next))
                .OrderBy(row => row.Slot)
                .Select(row => isOdd ? LocalWeiyangProjection.OddRow(row) : LocalWeiyangProjection.CompassRow(row))
                .ToArray();

            if (clearedSlots.Length > 0)
                frames.Add((14, Client110WeiyangPackets.ClearSlots(list, clearedSlots)));
            if (updatedRows.Length > 0)
                frames.Add((14, Client110WeiyangPackets.ItemRows(list, updatedRows)));
        }

        return frames.ToArray();
    }

    internal static async ValueTask ProjectWeiyangInventoryChanges110Async(
        RouteContext context,
        ushort sequence,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        CancellationToken token)
    {
        foreach (var (opcode, body) in BuildWeiyangInventoryChangePackets110(before, after))
            await NoticeAsync(context, sequence, opcode, body, token);
    }

    private static byte[] AvatarBagPacket110(LocalSpecialAssetsState state)
        => Client110MallGiftPackets.AvatarBag188(
            state.Items.Where(r => r.Location == 1 && r.Avatar is not null).Select(LocalSpecialAssetsModule.ItemView).ToArray(),
            state.AvatarExpansion);

    private static byte[] RuneBagPacket110(LocalCharacter character)
        => Client110MallGiftPackets.RuneBag188(
            character.Gameplay.SpecialAssets.Items
                .Where(r => r.Location == 46 && r.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
                .Select(LocalSpecialAssetsModule.ItemView).ToArray());

    private static byte[] RuneWornPacket110(LocalCharacter character)
        => Client110MallGiftPackets.RuneWorn188(
            character.Gameplay.SpecialAssets.Items
                .Where(r => r.Location == 3 && r.Template.Kind == LocalSpecialItemKind.RuneTotem)
                .Select(LocalSpecialAssetsModule.ItemView).ToArray());

    internal static async ValueTask ProjectPetBagAndCreatures110Async(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        LocalAssetsSnapshot assets,
        CancellationToken token)
    {
        var special = character.Gameplay.SpecialAssets;
        var petBagItems = special.Items.Where(r => r.Location == 7).Select(LocalSpecialAssetsModule.ItemView).ToArray();
        var petSupplies = assets.Items.Where(r => r.Location == 7 && r.Template.PetConsumable).Select(LocalAssetsModule.ItemView).ToArray();
        await NoticeAsync(context, sequence, Client110EntryPackets.CargoNoticeOpcode,
            Client110MallGiftPackets.PetBag188(petBagItems, petSupplies), token);

        var allPets = special.Items.Where(r => r.Pet is not null).ToArray();
        if (allPets.Length > 0)
        {
            await NoticeAsync(context, sequence, Client110MallGiftPackets.CreaturesNoticeOpcode,
                LocalSpecialAssetsPackets.Creatures(allPets.Select(r =>
                    LocalSpecialAssetsModule.CreatureView(r, special.TownDisplay, context.PetNames)).ToArray()), token);

            if (character.Id != 0)
            {
                foreach (var petRow in allPets.OrderBy(r => r.Pet!.NativeSerial))
                {
                    var p = petRow.Pet!;
                    if (p.NativeSerial != 0 && p.Satiety <= 100)
                    {
                        await NoticeAsync(context, sequence, Client110MallGiftPackets.PetSatietyNoticeOpcode,
                            Client110MallGiftPackets.PetSatiety10(p.NativeSerial, p.Satiety, character.Id), token);
                    }
                }
            }
        }
    }

    internal static (ushort Opcode, byte[] Body)[] BuildWornRestoreAfterMode1(
        LocalCharacter character,
        LocalAssetsSnapshot? assets,
        bool includeAvatars = false,
        bool includePet = false,
        bool includeRunes = false,
        bool includeOrdinary = true,
        ILocalPetNameCatalog? petNames = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        var notices = new List<(ushort Opcode, byte[] Body)>(8);
        var special = character.Gameplay.SpecialAssets;
        if (includeOrdinary && assets is not null)
            notices.Add((14, Client110AssetsPackets.OrdinaryWornDelta(BuildBagViews(assets, 3))));

        var wornAvatars = special.Items.Where(r => r.Location == 3 && r.Avatar is not null).Select(LocalSpecialAssetsModule.ItemView).ToArray();
        if (includeAvatars || wornAvatars.Length > 0)
            notices.Add((14, Client110MallGiftPackets.AvatarWorn188(wornAvatars)));

        var wornArtifacts = special.Items.Where(r => r.Location == 3 && r.Artifact is not null).Select(LocalSpecialAssetsModule.ItemView).ToArray();
        var wornPet = special.Items.SingleOrDefault(r => r.Location == 3 && r.Slot == 26 && r.Pet is not null);
        var wornPetSkin = special.Items.SingleOrDefault(r => r.Location == 3 && r.Slot == 33 && r.Pet is not null);
        if (includePet || wornArtifacts.Length > 0)
            notices.Add((14, Client110MallGiftPackets.ArtifactWorn188(wornArtifacts)));
        if (includePet || wornPet is not null || wornPetSkin is not null)
        {
            notices.Add((14, Client110MallGiftPackets.PetWorn188(
                wornPet is null ? null : LocalSpecialAssetsModule.ItemView(wornPet),
                wornPetSkin is null ? null : LocalSpecialAssetsModule.ItemView(wornPetSkin),
                character.Gameplay.PetSkinUnlocked)));
            var allPets = special.Items.Where(r => r.Pet is not null).ToArray();
            if (allPets.Length > 0)
            {
                notices.Add((Client110MallGiftPackets.CreaturesNoticeOpcode,
                    LocalSpecialAssetsPackets.Creatures(allPets.Select(r =>
                        LocalSpecialAssetsModule.CreatureView(r, special.TownDisplay, petNames)).ToArray())));
                if (character.Id != 0)
                {
                    foreach (var petRow in allPets.OrderBy(r => r.Pet!.NativeSerial))
                    {
                        var p = petRow.Pet!;
                        if (p.NativeSerial != 0 && p.Satiety <= 100)
                        {
                            notices.Add((Client110MallGiftPackets.PetSatietyNoticeOpcode,
                                Client110MallGiftPackets.PetSatiety10(p.NativeSerial, p.Satiety, character.Id)));
                        }
                    }
                }
            }
        }

        if (includeRunes || LocalSpecialAssetsModule.HasRuneRows(character))
        {
            notices.Add((Client110EntryPackets.CargoNoticeOpcode, RuneBagPacket110(character)));
            notices.Add((14, RuneWornPacket110(character)));
        }

        return [.. notices];
    }

    internal static async ValueTask ProjectAllWorn188Async(
        RouteContext context,
        ushort sequence,
        LocalCharacter character,
        LocalAssetsSnapshot? assets,
        CancellationToken token,
        bool includeAvatars = false,
        bool includePet = false,
        bool includeRunes = false,
        bool includeOrdinary = true)
    {
        foreach (var (opcode, body) in BuildWornRestoreAfterMode1(
            character, assets, includeAvatars, includePet, includeRunes, includeOrdinary, context.PetNames))
        {
            await NoticeAsync(context, sequence, opcode, body, token);
        }
    }

    public static byte[] OrdinaryBagPacket110(LocalAssetsSnapshot assets)
        => Client110AssetsPackets.OrdinaryBag(
            checked((uint)assets.Gold),
            checked((uint)assets.Coin),
            BuildBagViews(assets, 0),
            assets.BagExpansion);

    public static byte[] ConsumableSlotPacket110(LocalAssetsSnapshot assets, ushort slot)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var row = assets.Items.SingleOrDefault(item => item.Location == 0 && item.Slot == slot);
        return row is null
            ? Client110AssetsPackets.OrdinaryBagDelta(0, [], [slot])
            : Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(row)], []);
    }

    private static byte[] CargoPacket110(LocalAssetsSnapshot assets, byte list)
    {
        var items = BuildBagViews(assets, list);
        ushort capacity = list switch
        {
            2 => assets.PersonalCargoCapacity > 0 ? assets.PersonalCargoCapacity : (ushort)8,
            0x31 => checked((ushort)Math.Max(assets.ExtendedPersonalCargoCapacity, items.Length > 0 ? items[^1].Slot + 1 : 8)),
            12 => assets.AccountCargoCapacity,
            _ => throw new ProtocolException("Unsupported 110CN cargo list")
        };
        uint gold = list == 12 ? checked((uint)assets.AccountCargoGold) : 0u;
        return Client110AssetsPackets.Cargo(list, capacity, items, gold);
    }

    public static byte[] WeiyangOddBagPacket110(LocalAssetsSnapshot assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var rows = assets.Items
            .Where(row => row.Location == LocalWeiyangAssetRules.OddInventory)
            .OrderBy(row => row.Slot)
            .Select(LocalWeiyangProjection.OddRow)
            .ToArray();
        return Client110WeiyangPackets.Inventory(LocalWeiyangAssetRules.OddInventory, rows);
    }

    public static byte[] WeiyangCompassBagPacket110(LocalAssetsSnapshot assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var rows = assets.Items
            .Where(row => row.Location == LocalWeiyangAssetRules.CompassInventory)
            .OrderBy(row => row.Slot)
            .Select(LocalWeiyangProjection.CompassRow)
            .ToArray();
        return Client110WeiyangPackets.Inventory(LocalWeiyangAssetRules.CompassInventory, rows);
    }

    private static LocalPlayerMailRecipientRequest ReadRecipientQuery(ReadOnlySpan<byte> body)
    {
        try
        {
            return LocalPlayerMailPackets.ReadRecipient(body, LocalMailBodyForm.NativeFields, client110: true);
        }
        catch (ProtocolException)
        {
            // 110CN C324 uses 16B block cipher (slot 2) and may retain trailing zero block padding.
            return LocalPlayerMailPackets.ReadRecipient(body, LocalMailBodyForm.FinalizedPlaintext, client110: true);
        }
    }

    private static LocalPlayerMailSendRequest ReadPlayerMailSend(ushort opcode, ReadOnlySpan<byte> body)
    {
        try
        {
            return LocalPlayerMailPackets.ReadSend(opcode, body, LocalMailBodyForm.NativeFields, client110: true);
        }
        catch (ProtocolException)
        {
            // 110CN C94 (bs=4) and C315 (bs=8) may retain trailing zero block padding.
            return LocalPlayerMailPackets.ReadSend(opcode, body, LocalMailBodyForm.FinalizedPlaintext, client110: true);
        }
    }

    private static bool HasCompleteStats(LocalCharacterStats stats)
        => stats.Values.ContainsKey("hp_max") && stats.Values.ContainsKey("mp_max") && stats.Values.ContainsKey("weight");

    private static LocalSkillWireRow[] SkillWireRows(ImmutableArray<LocalLearnedSkill> rows)
        => rows.Select(r => new LocalSkillWireRow(r.Slot, r.Id, r.Level)).ToArray();

    private static byte[] EmptyCommandLocks()
    {
        var configuration = Enumerable.Repeat((byte)255, Client110SkillsMailPackets.LegacyCommandLockBytes).ToArray();
        configuration[186] = configuration[187] = 0;
        return configuration;
    }

    private static ushort PlayerMailErrorCode(LocalPlayerMailError error, ushort opcode) => checked((ushort)(opcode == 324
        ? error switch { LocalPlayerMailError.RecipientMissing => 21, LocalPlayerMailError.SelfSend => 7, _ => 2 }
        : error switch
        {
            LocalPlayerMailError.RecipientMissing => 3,
            LocalPlayerMailError.SelfSend => 7,
            LocalPlayerMailError.InsufficientGold => 10,
            LocalPlayerMailError.ReceiverGoldLimit => 14,
            LocalPlayerMailError.Empty => 22,
            LocalPlayerMailError.NotTradable => 23,
            LocalPlayerMailError.DailyGoldLimit => 95,
            LocalPlayerMailError.ItemLocked => 214,
            LocalPlayerMailError.AccountBound => 217,
            LocalPlayerMailError.LimitedPeriod => 219,
            LocalPlayerMailError.SenderLevel => 227,
            LocalPlayerMailError.ExpiredItem => 235,
            _ => 17
        }));

    private static ValueTask RecordPlayerMailAsync(RouteContext context, ushort opcode, string status, string? reason, LocalPlayerMailError error)
        => context.RecordResultAsync("Client110PlayerMail" + status, JsonSerializer.Serialize(new
        {
            Opcode = opcode,
            Reason = reason,
            Error = error,
            ClientUI = "NOT_OBSERVED"
        }));

    private sealed class ComboChainHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var groups = LocalComboPackets.ReadChains(packet.Body);
            var chains = groups.Select(group => new LocalComboGroup(group.RootSkillId, group.ChildSkillIds.ToImmutableArray())).ToImmutableArray();
            var result = await context.Session.SubmitAsync(new LocalComboChainSaveCommand(chains), token);
            var outcome = result.Outcome as LocalGameplayOutcome ?? throw new ProtocolException("Combination chain executor returned an unexpected result");
            await context.RecordResultAsync("Client110ComboChains" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision,
                Uploaded = LocalComboPackets.DescribeChains(groups),
                ClientUI = "NOT_OBSERVED"
            }));
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Skill account lease lost");
            return new("Client110ComboChains" + outcome.Result, outcome.Reason);
        }
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private static ValueTask ReplyAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask NoticeAsync(RouteContext context, ushort sequence, ushort opcode, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);
}
