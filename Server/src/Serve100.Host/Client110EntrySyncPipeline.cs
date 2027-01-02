using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Declarative 110CN town entry/bootstrap synchronization pipeline for C120 and C143.
/// Preserves the exact outer-to-inner execution order and projection gate boundary of the
/// original 7-layer decorator chain without nested route enumeration:
///
/// Outside SessionProjectionGate:
///   1. SocialVisibility (captures before-state, emits leave/town visibility after)
///   2. BakalRaidGameplayBridge (captures beforeRun, syncs channel 83 / flushes pending mail after)
///
/// Inside LocalSessionProjectionGate.Serialize:
///   - Pre-entry context enrichment: CommerceContext (cash purchase limits/policies)
///   - Core handler: LocalEntryModule (C120 / C143)
///   - Ordered post-entry stages:
///       a. AssetsSkills (188B bags + 1028B skill locks/tree)
///       b. QuestsCommerce (optional when quests catalog present: N561/N342/N292)
///       c. MallGift (CERA/mileage/limits/contracts/188B special containers/BattlePass)
///       d. Festival (N108 open_event/collect boxes/N2105 lottery)
///       e. DungeonSpecialRewards (N537/N1734)
/// </summary>
internal static class Client110EntrySyncPipeline
{
    public static void Apply(
        RouteTableBuilder builder,
        ILocalQuestCatalog? quests,
        ILocalCommerceCatalog? commerce,
        Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> mallGiftProjector,
        Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> festivalProjector,
        Client110BakalRaidModule.Client110BakalRaidCoordinator bakalCoordinator,
        bool unlockSpecialChannelQuests = false,
        LocalGuildLifecycleModule? guildLifecycle = null,
        bool enableAuctionState = false,
        LocalPartyWorld? parties = null,
        Client110GuildStateStore? guildExtStore = null,
        ILocalGuildStore? guildStore = null,
        Client110ReturnCatalog? returnCatalog = null,
        bool achievementEnabled = false,
        uint? stormCastleAdventureFame = null,
        bool adventureCollectionEnabled = false,
        IClient110DungeonAndLifeStore? dungeonAndLifeStore = null,
        Client110MonsterCollectionCatalog? monsterCollectionCatalog = null,
        bool itemDictionaryBookmarkEnabled = false,
        bool skinStorageEnabled = false,
        Client110AttendanceEventCatalogData? attendanceCatalog = null,
        Client110FestivalCatalog? festivalCatalog = null,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        Func<DateTimeOffset>? clock = null,
        Client110GrowthSupportCatalogData? growthSupportCatalog = null,
        ILocalExpertJobCatalog? expertJobs = null,
        IClient110AdvancedDungeonStore? elvenmereStore = null,
        Client110SocialModule.TownAudience? skinAudience = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(mallGiftProjector);
        ArgumentNullException.ThrowIfNull(festivalProjector);
        ArgumentNullException.ThrowIfNull(bakalCoordinator);

        foreach (ushort opcode in new ushort[] { LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode })
        {
            var key = RouteTableBuilder.GameKey(opcode);
            builder.Wrap(key, entryCore =>
            {
                IFrameHandler gatedCore = LocalSessionProjectionGate.Serialize(
                    new GatedEntrySyncHandler(
                        entryCore,
                        quests,
                        commerce,
                        mallGiftProjector,
                        festivalProjector,
                        unlockSpecialChannelQuests,
                        enableAuctionState,
                        returnCatalog, achievementEnabled, stormCastleAdventureFame, adventureCollectionEnabled,
                        dungeonAndLifeStore, monsterCollectionCatalog, itemDictionaryBookmarkEnabled, skinStorageEnabled,
                        attendanceCatalog, festivalCatalog, battlePass, clock, growthSupportCatalog, expertJobs, elvenmereStore, skinAudience));
                IFrameHandler guildWrapped = guildLifecycle is null && guildExtStore is null
                    ? gatedCore
                    : new GuildRestoreHandler(guildLifecycle, guildExtStore, guildStore, gatedCore);
                IFrameHandler bakalWrapped = Client110BakalRaidModule.WrapGameplayBridge(bakalCoordinator, guildWrapped);
                return Client110SocialModule.WrapVisibility(bakalWrapped, parties, bakalCoordinator);
            });
        }
    }

    private sealed class GuildRestoreHandler(
        LocalGuildLifecycleModule? guildLifecycle,
        Client110GuildStateStore? guildExtStore,
        ILocalGuildStore? guildStore,
        IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            if (result.Outcome is not ("LocalEntryAlreadyTownReady" or "LocalEntryTownSyncIgnored"))
            {
                if (guildLifecycle is not null)
                    await guildLifecycle.RestoreTownGuildAsync(context, packet.Sequence, token);

                if (guildExtStore is not null
                    && context.Client110Bridge
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Phase: LocalEntryPhase.TownReady, Selected.Gameplay.Guild: not null } acct)
                {
                    LocalGuildSnapshot? coreGuild = guildStore is not null
                        ? await guildStore.ReadGuildAsync(acct, token)
                        : null;
                    await Client110GuildManageModule.ProjectTownEntryAsync(context, coreGuild, guildExtStore, packet.Sequence, token);
                    await Client110GuildHallModule.ProjectTownHallAsync(context, coreGuild, guildExtStore, packet.Sequence, token);
                    await Client110GuildSocialExtModule.ProjectTownEntryAsync(context, coreGuild, guildExtStore, packet.Sequence, token);
                }
            }
            return result;
        }
    }

    private sealed class GatedEntrySyncHandler(
        IFrameHandler entryCore,
        ILocalQuestCatalog? quests,
        ILocalCommerceCatalog? commerce,
        Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> mallGiftProjector,
        Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> festivalProjector,
        bool unlockSpecialChannelQuests,
        bool enableAuctionState,
        Client110ReturnCatalog? returnCatalog, bool achievementEnabled,
        uint? stormCastleAdventureFame, bool adventureCollectionEnabled,
        IClient110DungeonAndLifeStore? dungeonAndLifeStore,
        Client110MonsterCollectionCatalog? monsterCollectionCatalog,
        bool itemDictionaryBookmarkEnabled,
        bool skinStorageEnabled,
        Client110AttendanceEventCatalogData? attendanceCatalog,
        Client110FestivalCatalog? festivalCatalog,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset>? clock,
        Client110GrowthSupportCatalogData? growthSupportCatalog,
        ILocalExpertJobCatalog? expertJobs,
        IClient110AdvancedDungeonStore? elvenmereStore,
        Client110SocialModule.TownAudience? skinAudience) : IFrameHandler
    {
        private sealed class SpecialLobbySyncStamp
        {
            public long Epoch;
            public ushort CharacterId;
            public int ChannelId;
            public bool Projected;
        }

        private readonly ConditionalWeakTable<GameSession, SpecialLobbySyncStamp> _specialLobbySync = new();

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var effectiveContext = Client110MallGiftModule.PrepareCommerceContext(context, commerce);
            var beforeAccount = effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (skinStorageEnabled && beforeAccount?.Selected is not null)
                await Client110SkinStorageModule.EnsurePreloadedAsync(effectiveContext, token);

            var result = await entryCore.HandleAsync(packet, effectiveContext, token);

            // 角色在副本阵亡(Hp==0)后掉线重登任意 110CN 普通频道或特殊大厅时，
            // 立即归一化恢复满血，避免滞留 Hp==0 导致城镇/特殊频道的商店、邮箱与礼盒全部被拒。
            if (effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() is
                {
                    Phase: LocalEntryPhase.TownReady or LocalEntryPhase.Selected,
                    Selected: { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 }
                } deadEntryAccount
                && effectiveContext.Session.Snapshot.Get<LocalDungeonState>() is not
                {
                    Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
                }
                && (deadEntryAccount.Phase == LocalEntryPhase.TownReady
                    || effectiveContext.Session.Snapshot.Get<LocalChannelState>() is
                    {
                        Kind: LocalChannelKind.SpecialLobby,
                        Ready: true
                    } lobbyChannel && LocalSpecialChannelRules.IsClient110(lobbyChannel.SpecialChannelId)))
            {
                try
                {
                    await effectiveContext.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                }
                catch (NotSupportedException)
                {
                    // 轻量单测桩未挂载 LocalRevivalExecutor 时安全忽略
                }
            }

            await Client110AssetsSkillsModule.ProjectEntryAsync(beforeAccount, packet, effectiveContext, result, token);
            if ((LocalEntryModule.IsInitialTownProjection(result) || result.Outcome == "LocalEntrySpecialLobbyLoading")
                && effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } titleChar })
                await Client110TitleBookModule.ProjectEntryAsync(effectiveContext, packet.Sequence, titleChar, token);
            if (quests is not null)
                await Client110QuestsCommerceModule.ProjectEntryAsync(packet, effectiveContext, result, quests, token, unlockSpecialChannelQuests);
            await mallGiftProjector(packet, effectiveContext, result, token);
            if (commerce?.ValorTraceTrade is { } valorTrace
                && (LocalEntryModule.IsInitialTownProjection(result) || result.Outcome == "LocalEntrySpecialLobbyLoading")
                && effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() is { } traceAccount
                && effectiveContext.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } traceAssets && traceAssets.BelongsTo(traceAccount))
            {
                await Client110QuestsCommerceModule.ProjectValorTraceCountsAsync(
                    effectiveContext, packet.Sequence, valorTrace.Counts(traceAssets, DateTimeOffset.UtcNow), token);
            }
            await festivalProjector(packet, effectiveContext, result, token);
            bool isTownInitial = LocalEntryModule.IsInitialTownProjection(result);
            bool isSpecialLobbyRepeat = false;
            if (effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } syncChar } syncAccount)
            {
                var lobbyStamp = _specialLobbySync.GetOrCreateValue(effectiveContext.Session);
                if (syncAccount.Phase == LocalEntryPhase.TownReady)
                {
                    lobbyStamp.Projected = false;
                }
                else if (!isTownInitial && beforeAccount?.Phase != LocalEntryPhase.TownReady)
                {
                    if (lobbyStamp.Projected
                        && lobbyStamp.Epoch == syncAccount.Epoch
                        && lobbyStamp.CharacterId == syncChar.Id
                        && lobbyStamp.ChannelId == effectiveContext.ChannelId)
                    {
                        isSpecialLobbyRepeat = true;
                    }
                    else
                    {
                        lobbyStamp.Epoch = syncAccount.Epoch;
                        lobbyStamp.CharacterId = syncChar.Id;
                        lobbyStamp.ChannelId = effectiveContext.ChannelId;
                        lobbyStamp.Projected = true;
                    }
                }
            }
            bool needEntryModules = isTownInitial
                || (!isSpecialLobbyRepeat && beforeAccount?.Phase != LocalEntryPhase.TownReady);
            bool needLobbyOrEntryModules = needEntryModules
                || (!isSpecialLobbyRepeat && result.Outcome == "LocalEntrySpecialLobbyLoading");

            if (attendanceCatalog is not null && festivalCatalog is not null && needLobbyOrEntryModules)
            {
                await Client110AttendanceEventsModule.ProjectEntryAsync(
                    effectiveContext, packet.Sequence, attendanceCatalog, festivalCatalog,
                    battlePass, clock ?? (() => DateTimeOffset.UtcNow), token);
            }
            if (growthSupportCatalog is not null && festivalCatalog is not null && needLobbyOrEntryModules)
            {
                await Client110GrowthSupportModule.ProjectEntryAsync(
                    effectiveContext, packet.Sequence, growthSupportCatalog, festivalCatalog,
                    clock ?? (() => DateTimeOffset.UtcNow), token);
            }
            await Client110DungeonModule.ProjectSpecialRewardEntryAsync(packet, effectiveContext, result, token);
            if (achievementEnabled && needEntryModules)
                await Client110AchievementModule.ProjectAsync(packet, effectiveContext, token);
            if (adventureCollectionEnabled && needEntryModules)
                await Client110AdventureCollectionModule.ProjectTownAsync(effectiveContext, packet.Sequence, token, quests);
            if (elvenmereStore is not null && quests is not null && needEntryModules)
                await Client110ElvenmereModule.ProjectTownQuestProgressAsync(
                    effectiveContext, packet.Sequence, quests, elvenmereStore, clock?.Invoke() ?? DateTimeOffset.UtcNow, token);
            if (monsterCollectionCatalog is not null && needEntryModules)
                await Client110MonsterCollectionModule.ProjectTownAsync(effectiveContext, packet.Sequence, monsterCollectionCatalog, token);
            if (itemDictionaryBookmarkEnabled && needEntryModules)
                await Client110ItemDictionaryBookmarkModule.ProjectTownAsync(effectiveContext, packet.Sequence, token);
            if (returnCatalog is not null && needEntryModules)
                await Client110ReturnModule.ProjectAsync(packet, effectiveContext, returnCatalog, token);
            if (dungeonAndLifeStore is not null && needEntryModules)
                await Client110DungeonAndLifeModule.ProjectEntryAsync(effectiveContext, packet.Sequence, dungeonAndLifeStore, token);
            if (skinStorageEnabled && needLobbyOrEntryModules)
                await Client110SkinStorageModule.ProjectTownEntryAsync(effectiveContext, packet.Sequence, token, skinAudience);
            if (result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered" or "LocalEntryTownReady"
                or "LocalEntrySpecialLobbyReady")
            {
                uint threshold = stormCastleAdventureFame ?? Serve100.Infrastructure.Resources.LocalDungeonCatalog.DefaultClient110StormCastleAdventureFame;
                await Client110DungeonModule.SendNoticeAsync(effectiveContext,
                    Client110DungeonPackets.VariableFameNoticeOpcode, packet.Sequence,
                    Client110DungeonPackets.StormCastleAdventureFame(threshold), token);
            }

            if (enableAuctionState && result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered"
                or "LocalEntryOculusLoading" or "LocalEntryOculusEntered"
                or "LocalEntrySpecialLobbyLoading" or "LocalEntrySpecialLobbyEntered"
                or "LocalEntryRaidLoading" or "LocalEntryRaidEntered")
            {
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    LocalAuctionPackets.ServiceStateOpcode, packet.Sequence, LocalAuctionPackets.ServiceState(0, true)), token);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    LocalAuctionPackets.ServiceStateOpcode, packet.Sequence, LocalAuctionPackets.ServiceState(1, true)), token);
            }

            if (effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } selected } account)
            {
                // N1352 (CinematicBitmap) / N1370 (StoryDigestInfo) / N2318 (SynopsisTableInfo)
                // 已前移至 LocalEntryModule 的 N124 (SceneCompleteOpcode) 之前下发，防止客户端在 N124 回调时误弹前情回顾。
                var assets = effectiveContext.Session.Snapshot.Get<LocalAssetsSnapshot>();
                uint fame = LocalActorProjection.ResolveClient110Fame(account, selected, assets);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110EntryPackets.FameUpdateNoticeOpcode, packet.Sequence,
                    Client110EntryPackets.FameUpdate(selected.Id, fame)), token);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110GrowthPackets.CustomOptionCollectionNoticeOpcode, packet.Sequence,
                    Client110GrowthPackets.CustomOptionCollectionNotice(
                        LocalCustomOptionCollectionRules.ToNoticeGroups(selected.Gameplay))), token);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode, packet.Sequence,
                    Client110AdvancedDungeonPackets.N2441ArbitratorGauge(
                        checked((uint)LocalArbitratorGaugeRules.Read(selected.Gameplay)))), token);
                var entryNow = clock?.Invoke() ?? DateTimeOffset.UtcNow;
                var mistState = await LocalMistHellpartyRules.ReadAccountStateAsync(
                    elvenmereStore, account.Account, entryNow, token);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110AdvancedDungeonPackets.MistHellpartyValueNoticeOpcode, packet.Sequence,
                    Client110AdvancedDungeonPackets.N2427MistHellpartyValue(
                        checked((uint)mistState.Gauge), mistState.UsedRewards)), token);
                var assaultState = await LocalHarlemHellRules.ReadAssaultStateAsync(
                    elvenmereStore, account.Account, selected.Id, entryNow, token);
                var (_, assaultWeekday) = LocalHarlemHellRules.CurrentAssaultDayAndWeekday(entryNow);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110DungeonPackets.AssaultModeDailyInfoNoticeOpcode, packet.Sequence,
                    Client110DungeonPackets.AssaultModeDailyInfoN1524(
                        assaultState.NormalClears, assaultState.HiddenClears, assaultWeekday)), token);
                await Client110WishModule.ProjectEntryAsync(effectiveContext, packet.Sequence, selected, token);
                await effectiveContext.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110GrowthPackets.EquipmentSpecificityNoticeOpcode, packet.Sequence,
                    Client110GrowthPackets.EquipmentSpecificityNotice(
                        LocalActorProjection.ResolveClient110EquipmentSpecificity(selected, assets))), token);
                if (account.Phase == LocalEntryPhase.TownReady)
                    await LocalExpertJobModule.ProjectAsync(effectiveContext, packet.Sequence, selected, token, expertJobs);
            }

            if (quests is not null && result.Outcome is "LocalEntryTownEntered" or "LocalEntryTownReady" or "LocalEntryAlreadyTownReady")
                await Client110QuestTownArrival.ProjectAsync(effectiveContext, beforeAccount, packet.Sequence, quests, token);

            return result;
        }
    }
}
