using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 原生春节活动、数据驱动热配表、春节大礼包(C510)、收集箱(C1015..1018)、附魔(C272)与全套养成道具 Host 业务桥接模块。
/// 全部容器刷新严格输出 188B N13/N14（含时装 AvatarSuffix、宠物栏、穿戴装备、共用库存、符文）；
/// 宠物饱食度输出 10B N103，疲劳值输出 11B N36，节日抽奖使用 110CN 实证 C1934(21B)/ACK1934(5B成/7B败)/N2105(13B)，
/// 绝不挂载被 110CN 魔界农场占用的 1910/2090。
/// </summary>
public static partial class Client110FestivalItemsModule
{
    private static readonly uint[] LegacyNativeCashPackages = [490709749u, 490709585u];

    private sealed class EntryProjectionStamp
    {
        public (Guid OwnerGuid, long Epoch, ushort CharacterId, long SelectionGeneration)? Owner;
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Client110FestivalCatalog? festivalCatalog = null)
        => Routes(entryRoutes, festivalCatalog, collectBoxes: null, clock: null, battlePass: null);

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Client110FestivalCatalog? festivalCatalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset>? clock = null,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalCommerceCatalog? commerce = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false,
        Action<uint>? preparePetSkin = null)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);
        var catalog = festivalCatalog ?? Client110FestivalCatalog.Empty;
        var resolvedClock = clock ?? (() => DateTimeOffset.UtcNow);
        var entryStamps = new ConditionalWeakTable<GameSession, EntryProjectionStamp>();

        var overrides = BuildCommandHandlers(catalog, collectBoxes, resolvedClock, battlePass, commerce, quests,
            unlockSpecialChannelQuests, preparePetSkin: preparePetSkin);
        return EnumerateRoutes(entryRoutes, catalog, collectBoxes, resolvedClock, battlePass, entryStamps, overrides);
    }

    internal static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalCommerceCatalog? commerce = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false,
        ILocalExperienceItemCatalog? experienceItems = null,
        Action<IEnumerable<uint>>? prepareCraft = null,
        ILocalBattlePassExperienceItemCatalog? battlePassExpCatalog = null,
        ILocalBackgroundCatalog? backgroundCatalog = null,
        Func<LocalQuestTicketDto, ushort, RouteContext, CancellationToken, ValueTask<RouteResult>>? epicOptionCrystalHandler = null,
        Action<uint, uint>? prepareAvatarConversion = null,
        Action<uint>? preparePetSkin = null,
        Client110MonsterCollectionCatalog? monsterCollectionCatalog = null,
        bool skinStorageEnabled = false,
        Client110AttendanceEventCatalogData? attendanceCatalog = null,
        Action<uint, uint>? preparePetEvolution = null,
        Client110GrowthSupportCatalogData? growthSupportCatalog = null,
        Client110NightmareCloisterCatalogData? nightmareCloisterCatalog = null,
        Client110ChnWeeklyMissionCatalogData? chnWeeklyMissionCatalog = null,
        ILocalExpertJobCatalog? expertJobs = null,
        ILocalDisguiseCatalog? disguises = null,
        Action<uint, uint>? prepareEpicDesign = null,
        Func<uint, LocalRidingPotionDefinition?>? ridingPotions = null)
    {
        var collectHandler = new CollectBoxHandler(catalog, collectBoxes, clock);
        var disguiseFollowUpHandler = new DisguiseFollowUpHandler();
        var potionHandler = new PotionHandler(experienceItems, quests, unlockSpecialChannelQuests, expertJobs, disguises);
        return new Dictionary<ushort, IFrameHandler>
        {
            [Client110FestivalItemsPackets.DisassembleOpcode] = new DisassembleHandler(battlePass, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.PotionOpcode] = potionHandler,
            [211] = disguiseFollowUpHandler,
            [212] = disguiseFollowUpHandler,
            [Client110FestivalItemsPackets.UpgradeOpcode] = new Upgrade80Handler(prepareCraft, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.QualityBoxOpcode] = new QualityBoxHandler(Client110FestivalItemsPackets.QualityBoxOpcode),
            [Client110FestivalItemsPackets.AvatarEmblemOpcode] = new AvatarEmblemHandler(quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.PurifyOpcode] = new Purify204Handler(prepareCraft),
            [Client110FestivalItemsPackets.AmplifyBookOpcode] = new AmplifyBook205Handler(prepareCraft),
            [Client110FestivalItemsPackets.TeleportOpcode] = new TeleportHandler(),
            [Client110FestivalItemsPackets.PrivilegeTeleportOpcode] = new PrivilegeTeleportHandler(),
            [Client110FestivalItemsPackets.AuraTeleportOpcode] = new AuraTeleportHandler(),
            [Client110FestivalItemsPackets.BeadEnchantOpcode] = new BeadEnchantHandler(prepareCraft, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.ForgeOpcode] = new Forge430Handler(prepareCraft, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.ItemActionOpcode] = new ItemAction507Handler(
                clock, battlePass, quests, unlockSpecialChannelQuests, battlePassExpCatalog, backgroundCatalog, epicOptionCrystalHandler, prepareAvatarConversion, preparePetSkin, monsterCollectionCatalog, skinStorageEnabled, attendanceCatalog, prepareEpicDesign, ridingPotions),
            [Client110FestivalItemsPackets.CashPackageOpenOpcode] = new CashPackage510Handler(catalog, clock, commerce),
            [Client110FestivalItemsPackets.PetEvolutionOpcode] = new PetEvolution874Handler(preparePetEvolution),
            [Client110FestivalItemsPackets.EquipmentEmblemOpcode] = new EquipmentEmblemHandler(quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.EquipmentSocketOpcode] = new EquipmentSocketHandler(quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.CollectBoxSelectOpcode] = collectHandler,
            [Client110FestivalItemsPackets.CollectBoxAddOpcode] = collectHandler,
            [Client110FestivalItemsPackets.CollectBoxRemoveOpcode] = collectHandler,
            [Client110FestivalItemsPackets.CollectBoxExtendOpcode] = collectHandler,
            [Client110FestivalItemsPackets.TextureChangeOpcode] = new Texture1538Handler(prepareCraft, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.InheritanceOpcode] = new Inheritance1722Handler(prepareCraft, quests, unlockSpecialChannelQuests),
            [Client110FestivalItemsPackets.MythologyQualityBoxOpcode] = new QualityBoxHandler(Client110FestivalItemsPackets.MythologyQualityBoxOpcode),
            [Client110FestivalItemsPackets.RemodelOpcode] = new Remodel1734Handler(prepareCraft),
            [Client110FestivalItemsPackets.MythologySingleQualityBoxOpcode] = new QualityBoxHandler(Client110FestivalItemsPackets.MythologySingleQualityBoxOpcode),
            [Client110FestivalItemsPackets.SirocoConvertOpcode] = new RaidConvert110Handler(Client110FestivalItemsPackets.SirocoConvertOpcode, prepareCraft),
            [Client110FestivalItemsPackets.BlackSelectionRandomOpcode] = new BlackSelection110Handler(Client110FestivalItemsPackets.BlackSelectionRandomOpcode, prepareCraft),
            [Client110FestivalItemsPackets.BlackSelectionApplyOpcode] = new BlackSelection110Handler(Client110FestivalItemsPackets.BlackSelectionApplyOpcode, prepareCraft),
            [Client110FestivalItemsPackets.OzmaConvertOpcode] = new RaidConvert110Handler(Client110FestivalItemsPackets.OzmaConvertOpcode, prepareCraft),
            [Client110FestivalItemsPackets.MythologyTransformOpcode] = new MythologyTransform1931Handler(prepareCraft),
            [Client110FestivalItemsPackets.FestivalLotteryOpcode] = new FestivalLottery1934Handler(),
            [Client110FestivalItemsPackets.BlackSelectionSelectOpcode] = new BlackSelection110Handler(Client110FestivalItemsPackets.BlackSelectionSelectOpcode, prepareCraft),
            [Client110FestivalItemsPackets.BlackSelectionTransferOpcode] = new BlackSelection110Handler(Client110FestivalItemsPackets.BlackSelectionTransferOpcode, prepareCraft),
            [Client110FestivalItemsPackets.EventRewardOpcode] = new EventReward680Handler(attendanceCatalog, growthSupportCatalog, nightmareCloisterCatalog, chnWeeklyMissionCatalog, catalog, battlePass, clock),
            [Client110FestivalItemsPackets.EpicTheoryOpcode] = new EpicTheory1873Handler(clock),
            [Client110FestivalItemsPackets.CardLotteryOpcode] = Client110CardLotteryModule.CommandHandler(),
            [Client110FestivalItemsPackets.ExchangePaymentItemOpcode] = Client110ExchangePaymentItemModule.CommandHandler()
        };
    }

    internal static Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> CreateEntryProjector(
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        Client110DaphneShelf? daphne = null,
        Client110SeriaShelf? seria = null)
    {
        var stamps = new ConditionalWeakTable<GameSession, EntryProjectionStamp>();
        return (packet, context, result, token) => ProjectEntryAsync(packet, context, result, catalog, collectBoxes, clock, battlePass, stamps, token, daphne, seria);
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> EnumerateRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass,
        ConditionalWeakTable<GameSession, EntryProjectionStamp> entryStamps,
        Dictionary<ushort, IFrameHandler> overrides)
    {
        foreach (var route in entryRoutes)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: 120 or 143 })
            {
                yield return new(route.Key, new EntryProjectionHandler(route.Value, catalog, collectBoxes, clock, battlePass, entryStamps));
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

    // ======================== 进城投影包装器 (120 / 143) ========================

    internal static uint? ResolveActiveBattlePassEndsAt(Func<LocalBattlePassDefinition?>? battlePass, DateTimeOffset now)
    {
        var schedule = battlePass?.Invoke()?.Schedule;
        if (schedule is null || !schedule.Active(now))
            return null;
        if (schedule.ActivityEndsAt is { } fixedEnds)
            return fixedEnds;
        // 常驻模式（Permanent）下，向 110CN 客户端下发动态合法截止时间戳（now + 180 天，不超过 signed 32-bit 上限），
        // 确保 Event 2520 图标开启且客户端正常显示剩余天数。
        long syntheticEnds = Math.Min(now.AddDays(180).ToUnixTimeSeconds(), int.MaxValue);
        return syntheticEnds > 0 ? checked((uint)syntheticEnds) : null;
    }

    private static async ValueTask ProjectEntryAsync(
        WirePacket packet,
        RouteContext context,
        RouteResult result,
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass,
        ConditionalWeakTable<GameSession, EntryProjectionStamp> stamps,
        CancellationToken token,
        Client110DaphneShelf? daphne = null,
        Client110SeriaShelf? seria = null)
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
            stamps.Remove(context.Session);
            return;
        }

        var stamp = stamps.GetOrCreateValue(context.Session);
        var ownerKey = (account.OwnerGuid, account.Epoch, character.Id, channelState?.SelectionGeneration ?? 0);
        bool freshCharacterEntry = result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered"
            or "LocalEntrySpecialLobbyLoading" or "LocalEntryOculusLoading" or "LocalEntryOculusEntered"
            or "LocalEntryRaidLoading" or "LocalEntryRaidEntered";
        if (!freshCharacterEntry && stamp.Owner == ownerKey)
            return;

        var now = clock();
        uint? battlePassEndsAt = ResolveActiveBattlePassEndsAt(battlePass, now);
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        var currentAssets = assets is not null && assets.Owner == account.OwnerGuid && assets.Epoch == account.Epoch
            && assets.CharacterId == character.Id
            ? assets
            : null;
        var activeEventIds = catalog.GetActiveEventIds();
        bool showSeria = inTown && currentAssets is not null && !catalog.SeriaProducts.IsEmpty && seria?.Available == true;
        if (showSeria)
            activeEventIds = activeEventIds.Add(Client110SeriaStore.EventId);
        bool showDaphne = inTown && currentAssets is not null && catalog.DaphneEnabled && daphne?.Available == true;
        if (showDaphne)
            activeEventIds = activeEventIds.Add(Client110DaphneStore.EventId);
        // Include all verified 110CN open_event flags permitted by the active content phase so EventManager::isOpenEvent unlocks
        // allowed raid/legion/special channels 24x7 without exposing higher-phase channels/events early.
        var endgameEvents = Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds;
        var combinedEventIds = new List<ushort>(activeEventIds.Length + endgameEvents.Length + 1);
        var seenEventIds = new HashSet<ushort>();
        for (int i = 0; i < activeEventIds.Length; i++)
            if (LocalContentPhaseRules.IsEventAllowed(catalog.ContentPhase, activeEventIds[i]) && seenEventIds.Add(activeEventIds[i]))
                combinedEventIds.Add(activeEventIds[i]);
        foreach (ushort endgameEventId in endgameEvents)
            if (LocalContentPhaseRules.IsEventAllowed(catalog.ContentPhase, endgameEventId) && seenEventIds.Add(endgameEventId))
                combinedEventIds.Add(endgameEventId);
        if (battlePassEndsAt is > 0 && LocalContentPhaseRules.IsEventAllowed(catalog.ContentPhase, Client110FestivalItemsPackets.BattlePassEventId))
        {
            if (seenEventIds.Add(Client110FestivalItemsPackets.BattlePassEventId))
                combinedEventIds.Add(Client110FestivalItemsPackets.BattlePassEventId);
            if (LocalContentPhaseRules.IsEventAllowed(catalog.ContentPhase, Client110AttendanceEventPackets.BattlePassCalendarEventId)
                && seenEventIds.Add(Client110AttendanceEventPackets.BattlePassCalendarEventId))
                combinedEventIds.Add(Client110AttendanceEventPackets.BattlePassCalendarEventId);
        }
        if (combinedEventIds.Count > 0)
        {
            await SendNoticeAsync(context, Client110FestivalItemsPackets.EventVisibilityOpcode, packet.Sequence,
                Client110FestivalItemsPackets.EventVisibility108(
                    Client110FateTown.OpenEventIds(combinedEventIds, context.Client110Fate),
                    battlePassEndsAt,
                    dailyAttendanceDoubleDaysMmdd: Client110FestivalItemsPackets.UpcomingSundayMmdd(now),
                    seriaShopYear: showSeria ? now.ToOffset(TimeSpan.FromHours(8)).Year : null),
                token);
        }

        if (combinedEventIds.Contains(Client110DuskyEvent.Id) && character.Level >= 110)
            await SendNoticeAsync(context, 2339, packet.Sequence, Client110DuskyEventModule.Notice(character.Gameplay.Dusky2666), token);

        if (catalog.ContentPhase >= LocalContentPhase.Cap100)
        {
            var collectBoxBodies = BuildCollectBoxProjectionPackets(account, character, catalog, collectBoxes, now);
            for (int i = 0; i < collectBoxBodies.Count; i++)
            {
                await SendNoticeAsync(context, Client110FestivalItemsPackets.CollectBoxNoticeOpcode, packet.Sequence,
                    collectBoxBodies[i], token);
            }
        }

        if (showSeria)
            await seria!.ProjectAsync(context, packet.Sequence, character, currentAssets!, now, token);
        if (showDaphne)
            await daphne!.ProjectAsync(context, packet.Sequence, character, currentAssets!, now, token);

        var summer = LocalMidsummer2021Rules.ReadClient110State(currentAssets, account);
        bool lotteryEnabled = combinedEventIds.Contains(Client110FestivalItemsPackets.FestivalLotteryEventId)
            || (catalog.ContentPhase >= LocalContentPhase.Cap110Basic && summer != LocalMidsummer2021State.Empty);
        if (lotteryEnabled)
        {
            await SendNoticeAsync(context, Client110FestivalItemsPackets.FestivalLotteryNoticeOpcode, packet.Sequence,
                Client110FestivalItemsPackets.FestivalLotteryNotice13(
                    -1, summer.Chance, summer.ClaimedMask, summer.CompleteClaimed, extra0: summer.ResetCount), token);
        }

        if (combinedEventIds.Contains(Client110FestivalItemsPackets.CardLotteryEventId))
        {
            await Client110CardLotteryModule.ProjectAsync(packet, context, token);
        }

        stamp.Owner = ownerKey;
    }

    private sealed class EntryProjectionHandler(
        IFrameHandler inner,
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock,
        Func<LocalBattlePassDefinition?>? battlePass,
        ConditionalWeakTable<GameSession, EntryProjectionStamp> stamps) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            await ProjectEntryAsync(packet, context, result, catalog, collectBoxes, clock, battlePass, stamps, token);
            return result;
        }
    }

    // ======================== C510 春节/点券大礼包开启 ========================

    private sealed class CashPackage510Handler(Client110FestivalCatalog catalog, Func<DateTimeOffset> clock, ILocalCommerceCatalog? commerce = null) : IFrameHandler
    {
        private static bool HasResolvedPackage(ILocalCommerceCatalog? commerce, uint templateId)
        {
            if (commerce is null) return false;
            if (commerce is LocalCommerceCatalog localCatalog && localCatalog.HasCashPackage(templateId)) return true;
            if ((commerce.FindGiftBox(templateId) ?? commerce.EnsureGiftBox(templateId)) is { RequestOpcode: Client110FestivalItemsPackets.CashPackageOpenOpcode })
                return true;
            if (commerce is LocalCommerceCatalog) return false;
            try { return commerce.ResolvePackage(templateId) is not null; }
            catch (InvalidDataException) { return false; }
        }

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalGiftBoxRequest box;
            try
            {
                box = Client110FestivalItemsPackets.ReadCashPackageOpen110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.CashPackageOpenOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(4), token);
                await context.RecordResultAsync("Client110CashPackageRejected", ex.Message);
                return new("Client110CashPackageRejected", ex.Message);
            }

            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var sourceItem = priorAssets is null
                ? null
                : LocalItemRules.All(priorAssets).SingleOrDefault(r => r.Location == 0 && r.Slot == box.Slot);
            bool springWhitelistHit = sourceItem is not null && catalog.IsSpringPackageAllowed(sourceItem.Template.TemplateId);
            bool nativeCatalogPackageHit = sourceItem is not null && HasResolvedPackage(commerce, sourceItem.Template.TemplateId);

            // 若热配表配置了春节大礼包白名单，且源槽位物品既不在春节白名单、也不在已解析的 110CN 原生礼包目录或旧金秋双包内，则安全拒绝
            if (sourceItem is not null
                && !catalog.SpringPackages.IsDefaultOrEmpty
                && !springWhitelistHit
                && !nativeCatalogPackageHit
                && !LegacyNativeCashPackages.Contains(sourceItem.Template.TemplateId))
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.CashPackageOpenOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(4), token);
                await context.RecordResultAsync("Client110CashPackageRejected", JsonSerializer.Serialize(new
                {
                    box.Slot,
                    TemplateId = sourceItem.Template.TemplateId,
                    Reason = "Package template is not enabled in festival_catalog_110.json springPackages"
                }));
                return new("Client110CashPackageRejected", "Package template is not in 110CN springPackages whitelist");
            }

            var command = new LocalCashPackageOpenCommand(packet.Sequence, box.Slot)
            {
                Selections = box.Selections.Select(s => new LocalGiftBoxSelection(s.TemplateId, s.Option)).ToImmutableArray(),
                Body = ImmutableArray.Create(packet.Body.ToArray())
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Commerce owner omitted its C510 result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Commerce account owner is retired");

            await context.RecordResultAsync("Client110CashPackage" + outcome.Result, JsonSerializer.Serialize(new
            {
                box.Slot,
                SourceTemplateId = sourceItem?.Template.TemplateId,
                SpringWhitelistHit = springWhitelistHit,
                outcome.Reason,
                Error = outcome.FailureError,
                outcome.GiftFailure,
                Revision = outcome.Account.Selected?.Revision
            }));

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
                await SendAckAsync(context, Client110FestivalItemsPackets.CashPackageOpenOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(error), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(notice), token);
                await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
                return new("Client110CashPackage" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("C510 omitted its committed assets");
            var character = outcome.Account.Selected ?? throw new ProtocolException("C510 omitted its selected character");

            await SendAckAsync(context, Client110FestivalItemsPackets.CashPackageOpenOpcode, packet.Sequence,
                LocalCommercePackets.CashPackageOpened(box.Slot), token);
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, priorAssets, assets, token);
            if (outcome.RefreshCommonInventory
                || assets.Items.Any(row => row.Location == LocalItemRules.CommonInventoryLocation)
                || (priorAssets?.Items.Any(row => row.Location == LocalItemRules.CommonInventoryLocation) ?? false))
            {
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CommonInventoryPacket188(assets), token);
            }

            var special = character.Gameplay.SpecialAssets;
            if (outcome.GiftSpecialGrants.Any(row => row.Template.Kind == LocalSpecialItemKind.Avatar)
                || outcome.RefreshAvatarCapacity)
            {
                await SendNoticeAsync(context, 13, packet.Sequence, AvatarBagPacket188(character), token);
            }

            if (outcome.GiftSpecialGrants.Any(row => row.Template.Kind is LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact)
                || outcome.RefreshPets
                || assets.Items.Any(row => row.Location == 7))
            {
                await SendNoticeAsync(context, 13, packet.Sequence, PetBagPacket188(character, assets), token);
                await SendNoticeAsync(context, 105, packet.Sequence, CreaturesPacket(special, context.PetNames), token);
            }

            if (outcome.GiftSpecialGrants.Any(row => row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone))
            {
                await SendNoticeAsync(context, 13, packet.Sequence, RuneBagPacket188(character), token);
                await SendNoticeAsync(context, 14, packet.Sequence, RuneWornPacket188(character), token);
            }

            if (outcome.PremiumChanged)
            {
                await Client110MallGiftModule.ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, DateTimeOffset.UtcNow, includeZeroCharSlots: false, token);
            }

            if (outcome.RefreshPersonalCargo)
                await SendCargo188Async(context, packet.Sequence, assets, 2, token);

            if (outcome.GiftRewards.Any(reward => reward.EpicPiece))
            {
                await SendNoticeAsync(context, LocalEpicBookPackets.Opcode, packet.Sequence,
                    LocalEpicBookPackets.Snapshot(assets.EpicPieces), token);
            }

            await Client110ItemUsage.AfterGiftAsync(context, packet.Sequence, outcome, clock(), token);
            return new("Client110CashPackage" + outcome.Result);
        }
    }

    // ======================== C44 药水、经验胶囊与宠物饲料 ========================

    private sealed class PotionHandler(
        ILocalExperienceItemCatalog? experienceItems = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false,
        ILocalExpertJobCatalog? expertJobs = null,
        ILocalDisguiseCatalog? disguises = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var use = Client110FestivalItemsPackets.ReadPotion110(packet.Body);

            // 110CN 副职业设计图 / 配方书走 C44：在药水前分流到 LocalExpertJobCommand(Learn) 并输出 188B 背包增量与 N205。
            if (expertJobs is not null && use.List == 0
                && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } beforeAssets
                && beforeAssets.Items.FirstOrDefault(item => item.Location == 0 && item.Slot == use.Slot) is { } recipeSource
                && expertJobs.FindRecipe(recipeSource.Template.TemplateId) is not null)
            {
                if (context.NativeRequestIsNew == false || use.TemplateId != recipeSource.Template.TemplateId)
                {
                    await SendAckAsync(context, Client110FestivalItemsPackets.PotionOpcode, packet.Sequence,
                        LocalPotionPackets.Rejected(use), token);
                    return new("LocalExpertJobRejected", context.NativeRequestIsNew == false
                        ? "Old native recipe request" : "Recipe source identity changed");
                }
                var learnEffect = await context.Session.SubmitAsync(
                    new LocalExpertJobCommand(packet.Sequence, LocalExpertJobOperation.Learn, use.TemplateId,
                        SourceSlot: checked((short)use.Slot)), token);
                var learnOutcome = learnEffect.Outcome as LocalExpertJobOutcome
                    ?? throw new ProtocolException("Recipe owner omitted its result");
                if (learnOutcome.LeaseLost)
                    throw new ProtocolException("Recipe owner is retired");
                await SendAckAsync(context, Client110FestivalItemsPackets.PotionOpcode, packet.Sequence,
                    learnOutcome.Result is null || learnOutcome.Replayed
                        ? LocalPotionPackets.Rejected(use)
                        : LocalPotionPackets.Accepted(use), token);
                if (learnOutcome.Result is not null)
                    await LocalExpertJobModule.Publish(context, packet.Sequence, learnOutcome, token, expertJobs, beforeAssets);
                await context.RecordResultAsync("LocalExpertJob" + learnOutcome.Status, learnOutcome.Reason);
                return new("LocalExpertJob" + learnOutcome.Status, learnOutcome.Reason);
            }

            // 110CN 经验药水 / 经验胶囊同样走 C44，必须优先分流到 LocalExperienceItemCommand 并按 110CN 协议回推 188B 资产与角色刷新。
            if (experienceItems?.GetExperienceItem(use.TemplateId) is not null)
                return await HandleExperienceItemAsync(use, packet.Sequence, context, quests, unlockSpecialChannelQuests, token);

            // 110CN 变装玩具 / 变装书（[disguise] / [random disguise]，如 490714401 徐福记变装玩具）走 C44 消费并下发 ACK44 + 188B N14。
            if (disguises?.Find(use.TemplateId) is not null)
            {
                var disguiseEffect = await context.Session.SubmitAsync(
                    new LocalDisguiseUseCommand(new(packet.Sequence, use.Slot, use.List, use.NativeReference, use.TemplateId, use.Reserved)),
                    token);
                var disguiseOutcome = disguiseEffect.Outcome as LocalDisguiseOutcome
                    ?? throw new ProtocolException("Disguise owner omitted its result");
                if (disguiseOutcome.Result == LocalDisguiseStatus.LeaseLost)
                    throw new ProtocolException("Disguise account owner is retired");

                var disguiseBodies = new List<(byte Class, ushort Opcode, byte[] Body)>
                {
                    (1, Client110FestivalItemsPackets.PotionOpcode,
                        disguiseOutcome.Result == LocalDisguiseStatus.Used
                            ? LocalPotionPackets.Accepted(use)
                            : LocalPotionPackets.Rejected(use))
                };
                if (disguiseOutcome.Result is LocalDisguiseStatus.Used or LocalDisguiseStatus.Replay
                    && disguiseOutcome.Assets is { } disguiseAssets)
                {
                    disguiseBodies.Add((0, 14, ConsumableSlotDelta188(disguiseAssets, use.Slot)));
                }
                await SendAllAsync(context, packet.Sequence, disguiseBodies, token);
                await context.RecordResultAsync("Client110Disguise" + disguiseOutcome.Result, JsonSerializer.Serialize(new
                {
                    use.TemplateId,
                    use.Slot,
                    use.List,
                    disguiseOutcome.Reason,
                    Revision = disguiseOutcome.Assets?.Revision
                }));
                return new("Client110Disguise" + disguiseOutcome.Result, disguiseOutcome.Reason);
            }

            return await ConsumeAsync(use, packet, context, token);
        }

        private async ValueTask<RouteResult> ConsumeAsync(
            LocalPotionUseRequest use, WirePacket packet, RouteContext context, CancellationToken token)
        {
            var command = new LocalPotionUseCommand(packet.Sequence, use.Slot, use.List, use.NativeReference, use.TemplateId, use.Reserved)
            {
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            };
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalPotionOutcome
                ?? throw new ProtocolException("Potion owner omitted its result");
            if (outcome.Result == LocalPotionStatus.LeaseLost)
                throw new ProtocolException("Potion account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.PotionOpcode,
                    outcome.Result == LocalPotionStatus.Used
                        ? LocalPotionPackets.Accepted(use)
                        : LocalPotionPackets.Rejected(use))
            };

            if (outcome.Result is LocalPotionStatus.Used or LocalPotionStatus.Replay)
            {
                var assets = outcome.Assets ?? throw new ProtocolException("Potion omitted its committed inventory");
                var character = outcome.Account.Selected ?? throw new ProtocolException("Potion omitted its selected character");
                if (outcome.PetFed)
                {
                    var pet = character.Gameplay.SpecialAssets.Items
                        .SingleOrDefault(x => x.Location == 3 && x.Slot == 26)?.Pet;
                    if (pet is not null)
                    {
                        bodies.Add((0, Client110SocialPackets.PetSatietyOpcode,
                            Client110SocialPackets.PetSatiety(pet.NativeSerial, pet.Satiety, character.Id)));
                    }
                    bodies.Add((0, 13, PetBagPacket188(character, assets)));
                    if (use.List == 0)
                        bodies.Add((0, 14, ConsumableSlotDelta188(assets, use.Slot)));
                }
                else if (!outcome.PreservedQuickSlotRoar)
                {
                    // 自动斗神在原快捷格保留同一个实例，成功时只回 ACK44。
                    // 普通药、猫头鹰及重放仍需按已提交的库存纠正数量。
                    bodies.Add((0, 14, ConsumableSlotDelta188(assets, use.Slot)));
                }

                if (outcome.Result == LocalPotionStatus.Used && outcome.WatcherGaugeChanged)
                    bodies.Add((0, LocalWatcherPackets.GaugeOpcode110, LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(character.Gameplay))));
                if (outcome.Result == LocalPotionStatus.Used && outcome.QuestProgressChanged && quests is not null)
                {
                    bool inDungeon = context.Session.Snapshot.Get<LocalDungeonState>() is
                    {
                        Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
                    };
                    bodies.Add((0, Client110QuestPackets.ActiveQuestsOpcode,
                        Client110DungeonModule.BuildActiveQuestsN561(character, assets, quests, inDungeon)));
                }
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110Potion" + outcome.Result, JsonSerializer.Serialize(new
            {
                use.TemplateId,
                use.Slot,
                use.List,
                outcome.PetFed,
                outcome.PreservedQuickSlotRoar,
                OwlSummoned = outcome.OwlSummon is not null,
                outcome.Reason,
                Revision = outcome.Account.Selected?.Revision
            }));
            return new("Client110Potion" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleExperienceItemAsync(
            LocalPotionUseRequest use,
            ushort sequence,
            RouteContext context,
            ILocalQuestCatalog? quests,
            bool unlockSpecialChannelQuests,
            CancellationToken token)
        {
            var effect = await context.Session.SubmitAsync(
                new LocalExperienceItemCommand(sequence, use.Slot, use.List, use.NativeReference, use.TemplateId, use.Reserved), token);
            var outcome = effect.Outcome as LocalExperienceItemOutcome
                ?? throw new ProtocolException("Experience item owner omitted its result");
            if (outcome.Result == LocalExperienceItemStatus.LeaseLost)
                throw new ProtocolException("Experience item account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, Client110FestivalItemsPackets.PotionOpcode,
                    outcome.Result == LocalExperienceItemStatus.Used
                        ? LocalPotionPackets.Accepted(use)
                        : LocalPotionPackets.Rejected(use))
            };

            if (outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Experience item omitted its committed character or inventory");
                if (outcome.InDungeon)
                {
                    bodies.Add((0, 37, LocalEntryModule.CharacterState(character)));
                }
                else
                {
                    var actor = LocalEntryModule.View(character);
                    bodies.Add((0, 37, LocalEntryModule.CharacterState(character)));
                    bodies.Add((0, 2, LocalActorProjection.Mode0(context, actor)));
                    bodies.Add((0, 2, LocalActorProjection.Mode1(context, actor, true, assets)));
                    foreach (var (wornOpcode, wornBody) in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets))
                        bodies.Add((0, wornOpcode, wornBody));
                    bodies.Add((0, 19, LocalSkillsModule.SkillsBody(character)));
                    AddQuests110(bodies, character, assets, quests, unlockSpecialChannelQuests, context.PreparedQuestTicket);
                }
                bodies.Add((0, 14, ConsumableSlotDelta188(assets, use.Slot)));
            }

            await SendAllAsync(context, sequence, bodies, token);
            await context.RecordResultAsync("Client110ExperienceItem" + outcome.Result, JsonSerializer.Serialize(new
            {
                use.TemplateId,
                use.Slot,
                outcome.ExperienceAward,
                outcome.InDungeon,
                outcome.Reason,
                Level = outcome.Account.Selected?.Level
            }));
            return new("Client110ExperienceItem" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C211 / C212 变装生效与取消（无 ACK，仅投影 110CN N2 Mode0） ========================

    private sealed class DisguiseFollowUpHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            SessionCommand command;
            if (packet.Opcode == 211)
            {
                var request = LocalDisguisePackets.Read(packet.Body);
                command = new LocalDisguiseApplyCommand(packet.Sequence, request.Kind, request.Form, request.Source);
            }
            else
            {
                // 贵族机要切棋盘等场景客户端可能附带发送 C212（0B 或零填充），无活跃变装时保持静默兼容。
                if (packet.Body.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                    LocalDisguisePackets.ReadCancel(packet.Body);
                command = new LocalDisguiseCancelCommand(packet.Sequence);
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalDisguiseOutcome
                ?? throw new ProtocolException("Disguise owner omitted its result");
            if (outcome.Result == LocalDisguiseStatus.LeaseLost)
                throw new ProtocolException("Disguise account owner is retired");

            if (outcome.Result is LocalDisguiseStatus.Applied or LocalDisguiseStatus.Cancelled or LocalDisguiseStatus.Replay
                && outcome.Account.Selected is { } character)
            {
                var run = context.Session.Snapshot.Get<LocalDungeonState>();
                if (outcome.Account.Phase is LocalEntryPhase.TownReady or LocalEntryPhase.Selected
                    && (run is null || !run.Current(outcome.Account) || run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
                {
                    var view = LocalEntryModule.View(character);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, packet.Sequence,
                        LocalActorProjection.Mode0(context, view)), token);
                }
            }

            string resultName = packet.Opcode == 212 && outcome.Result == LocalDisguiseStatus.Rejected
                ? "Client110DisguiseCancelObserved"
                : "Client110Disguise" + outcome.Result;
            await context.RecordResultAsync(resultName, JsonSerializer.Serialize(new
            {
                packet.Opcode,
                outcome.Reason,
                Revision = outcome.Assets?.Revision
            }));
            return new(resultName, outcome.Reason);
        }
    }


    // ======================== C1015..1018 春节收集箱 ========================

    private sealed class CollectBoxHandler(
        Client110FestivalCatalog catalog,
        ILocalCollectBoxes? collectBoxes,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalCollectBoxRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadCollectBox110(packet.Opcode, packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(0x12), token);
                return new("Client110CollectBoxRejected", ex.Message);
            }

            var action = packet.Opcode switch
            {
                Client110FestivalItemsPackets.CollectBoxSelectOpcode => LocalCollectBoxAction.Select,
                Client110FestivalItemsPackets.CollectBoxAddOpcode => LocalCollectBoxAction.Add,
                Client110FestivalItemsPackets.CollectBoxRemoveOpcode => LocalCollectBoxAction.Remove,
                _ => LocalCollectBoxAction.Extend
            };

            var effect = await context.Session.SubmitAsync(
                new LocalCollectBoxCommand(action, request.Box, request.Slot, request.Item), token);
            var outcome = effect.Outcome as LocalCollectBoxOutcome
                ?? throw new ProtocolException("Collect box owner omitted its result");
            if (outcome.Retired)
                throw new ProtocolException("Collection account owner is retired");

            if (outcome.Success)
            {
                if (outcome.InventorySlot is ushort slot && outcome.Assets is { } assets)
                    await SendNoticeAsync(context, 14, packet.Sequence, ConsumableSlotDelta188(assets, slot), token);

                var character = outcome.Account.Selected ?? throw new ProtocolException("Collect box omitted selected character");
                byte selectedBox = character.Gameplay.CollectBox?.Selected ?? 0;
                byte[] stateBody = BuildSingleCollectBoxPacket(outcome.Account, character, request.Box, selectedBox, catalog, collectBoxes, clock());
                await SendNoticeAsync(context, Client110FestivalItemsPackets.CollectBoxNoticeOpcode, packet.Sequence, stateBody, token);
                await SendAckAsync(context, packet.Opcode, packet.Sequence, LocalCollectBoxPackets.Accepted(packet.Opcode, request), token);
                if (outcome.Assets is { } boxAssets)
                {
                    uint boxFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, character, boxAssets);
                    await SendNoticeAsync(context, Client110EntryPackets.FameUpdateNoticeOpcode, packet.Sequence,
                        Client110EntryPackets.FameUpdate(character.Id, boxFame), token);
                }
            }
            else
            {
                ushort error = outcome.Reason switch
                {
                    "Collection slot is occupied" => 0x17,
                    "No space for the collected bead" => 4,
                    "Unknown collection box" or "This historical collection is closed" or "This collection cannot be extended" => 0x5F,
                    _ => 0x12
                };
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110FestivalItemsPackets.Rejected3B(error), token);
            }

            return new("Client110CollectBox" + outcome.Status, outcome.Reason);
        }
    }


    // ======================== C1934 新版节日/仲夏抽奖 (21B -> 5B/7B ACK1934 + 13B N2105) ========================

    private sealed class FestivalLottery1934Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110FestivalLotteryRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadFestivalLottery110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.FestivalLotteryOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.FestivalLotteryRejected7(), token);
                return new("Client110FestivalLotteryRejected", ex.Message);
            }

            var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect = await context.Session.SubmitAsync(
                new LocalMidsummer2021Command(packet.Sequence, request.Action), token);
            var outcome = effect.Outcome as LocalMidsummer2021Outcome
                ?? throw new ProtocolException("Festival lottery owner omitted its outcome");
            if (outcome.Result == LocalMidsummer2021Status.LeaseLost)
                throw new ProtocolException("Festival lottery account owner was retired");

            bool success = outcome.Result is LocalMidsummer2021Status.Drawn
                or LocalMidsummer2021Status.Claimed
                or LocalMidsummer2021Status.Replay;

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (success && outcome.Assets is { } assets)
            {
                foreach (var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(priorAssets, assets))
                    bodies.Add((0, frame.Opcode, frame.Body));
                bodies.Add((0, 13, CommonInventoryPacket188(assets)));
            }

            bodies.Add((1, Client110FestivalItemsPackets.FestivalLotteryOpcode,
                success
                    ? Client110FestivalItemsPackets.FestivalLotteryAccepted5(0)
                    : Client110FestivalItemsPackets.FestivalLotteryRejected7()));

            if (outcome.Assets is { } current)
            {
                var state = LocalMidsummer2021Rules.ReadClient110State(current, outcome.Account);
                bodies.Add((0, Client110FestivalItemsPackets.FestivalLotteryNoticeOpcode,
                    Client110FestivalItemsPackets.FestivalLotteryNotice13(
                        success ? outcome.ResultIndex : -1,
                        state.Chance,
                        state.ClaimedMask,
                        state.CompleteClaimed,
                        extra0: state.ResetCount)));
            }

            if (success && outcome.MailDelivered && outcome.Account.Selected is { } mailOwner)
            {
                int unread = LocalMailboxRules.Project(mailOwner.Gameplay.Mailbox).Unread;
                bodies.Add((0, 99, LocalMailPackets.AlarmCount(unread)));
                bodies.Add((0, LocalServerNoticePackets.Opcode,
                    LocalServerNoticePackets.Announcement("背包空间不足，抽奖奖励已发送至您的邮箱，请及时查收。")));
            }

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110FestivalLottery" + outcome.Result, JsonSerializer.Serialize(new
            {
                request.Action,
                request.ExtraParam,
                outcome.ResultIndex,
                outcome.MailDelivered,
                outcome.Reason,
                State = outcome.Assets?.Summer2021
            }));
            return new("Client110FestivalLottery" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C680 通用活动领奖 (非对称 7B 失败红线: U8(0)+U16(err)+I32(eventId)) ========================

    private sealed class EventReward680Handler(
        Client110AttendanceEventCatalogData? attendanceCatalog,
        Client110GrowthSupportCatalogData? growthSupportCatalog,
        Client110NightmareCloisterCatalogData? nightmareCloisterCatalog,
        Client110ChnWeeklyMissionCatalogData? chnWeeklyMissionCatalog,
        Client110FestivalCatalog festivalCatalog,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EventRewardRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadEventReward110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.EventRewardOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.EventRewardRejected7(0), token);
                return new("Client110EventRewardRejected", ex.Message);
            }

            if (request.EventId == Client110AttendanceEventPackets.HoneyTimeEventId && attendanceCatalog is not null)
            {
                return await Client110AttendanceEventsModule.HandleHoneyTime680Async(
                    request, packet.Sequence, context, attendanceCatalog, festivalCatalog, battlePass, clock, token);
            }

            if (growthSupportCatalog is not null && Client110GrowthSupportModule.IsGrowthSupportEventId(request.EventId))
            {
                return await Client110GrowthSupportModule.HandleEventReward680Async(
                    request, packet.Sequence, context, growthSupportCatalog, festivalCatalog, clock, token);
            }

            if (nightmareCloisterCatalog is { IsEnabled: true }
                && request.EventId == Client110NightmareCloisterPackets.BookEventId)
            {
                return await Client110NightmareCloisterModule.HandleEventReward680Async(
                    request, packet.Sequence, context, nightmareCloisterCatalog, token);
            }

            if (chnWeeklyMissionCatalog is { IsEnabled: true }
                && request.EventId == Client110ChnWeeklyMissionPackets.EventId)
            {
                return await Client110ChnWeeklyMissionModule.HandleEventReward680Async(
                    request, packet.Sequence, context, chnWeeklyMissionCatalog, clock, token);
            }

            // 未挂载实体发奖的活动（如已关闭的 2023 活动 389 或历史活动 312）严格返回 7B ACK680 拒绝，避免客户端流读穿或死等。
            await SendAckAsync(context, Client110FestivalItemsPackets.EventRewardOpcode, packet.Sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId, errorCode: 0), token);
            await context.RecordResultAsync("Client110EventRewardRejected", JsonSerializer.Serialize(new
            {
                request.EventId,
                request.Parameter0,
                request.Parameter1,
                Reason = "Event reward is not active on this server"
            }));
            return new("Client110EventRewardRejected", $"Event {request.EventId} reward is not active");
        }
    }

    // ======================== C1873 史诗学概论 (25B -> 5B/3B ACK1873 + 361B N2035) ========================

    private sealed class EpicTheory1873Handler(Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EpicTheoryRequest request;
            try
            {
                request = Client110FestivalItemsPackets.ReadEpicTheory110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110FestivalItemsPackets.EpicTheoryOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.EpicTheoryRejected3(), token);
                return new("Client110EpicTheoryRejected", ex.Message);
            }

            // action 4(进度刷新) / 5(面板打开查询) / 6(状态同步) 为纯查询/刷新动作：下发 361B N2035 + 5B ACK1873 防止界面卡死。
            if (request.Action is 4 or 5 or 6)
            {
                uint nowSec = checked((uint)Math.Max(0L, clock().ToUnixTimeSeconds()));
                await SendAllAsync(context, packet.Sequence,
                [
                    (0, Client110FestivalItemsPackets.EpicTheoryInfoNoticeOpcode,
                        Client110FestivalItemsPackets.EpicTheoryInfoNotice361(nowSec)),
                    (1, Client110FestivalItemsPackets.EpicTheoryOpcode,
                        Client110FestivalItemsPackets.EpicTheoryAccepted5(request.Action))
                ], token);
                return new("Client110EpicTheorySynced");
            }

            await SendAckAsync(context, Client110FestivalItemsPackets.EpicTheoryOpcode, packet.Sequence,
                Client110FestivalItemsPackets.EpicTheoryRejected3(), token);
            return new("Client110EpicTheoryRejected", $"Unsupported epic theory action {request.Action}");
        }
    }

}
