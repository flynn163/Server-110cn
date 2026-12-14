using Microsoft.Extensions.DependencyInjection;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class GameplayRoutes
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Create(IServiceProvider services,bool delegatedCombat,bool raidLobbies=false,bool client110Bridge=false)
    {
        if(client110Bridge)
        {
            return CreateClient110BridgeRoutes(services, raidLobbies);
        }
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        var questModule=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync,services.GetRequiredService<ILocalExpertJobCatalog>());
        var routes = services.GetRequiredService<LocalEntryModule>().Routes();
        if(services.GetRequiredService<LocalEntryModule>().AdventureDirectory is {} adventureDirectory)
        {
            var roster=services.GetRequiredService<ILocalAradRosterProvider>();
            var economy=services.GetRequiredService<LocalAradEconomyCatalog>();
            routes=routes.Concat(LocalAdventureEconomyModule.Routes(adventureDirectory,quests))
                .Concat(LocalAradRuntimeModule.Routes(adventureDirectory,services.GetRequiredService<LocalAradRuntimeCatalog>(),
                    services.GetRequiredService<LocalAradConquestCatalog>()))
                .Concat(LocalAradEconomyModule.Routes(adventureDirectory,economy,account=>roster.Freeze(account).Build))
                .Concat(LocalAradPresetModule.Routes(roster))
                .Concat(LocalAradConquestModule.Routes(services.GetRequiredService<LocalAradConquestCatalog>()));
        }
        routes = LocalSkillsModule.Routes(routes, quests);
        routes = LocalAssetsModule.Routes(routes, services.GetRequiredService<LocalInventorySortCatalog>().Prepare);
        routes = LocalSpecialAssetsModule.Routes(routes, services.GetRequiredService<LocalAvatarCloneCatalog>().Prepare);
        routes = questModule.Routes(routes)
            .Concat(LocalCommerceModule.Routes())
            .Concat(LocalLotteryModule.Routes())
            .Concat(LocalEquipmentCraftModule.Routes(ids =>
            {
                var prepared=ids.ToArray();
                services.GetRequiredService<LocalEquipmentCraftCatalog>().Prepare(prepared);
                services.GetRequiredService<LocalPvfItemTemplates>().Prepare(prepared);
            }))
            .Concat(LocalPotionModule.Routes())
            .Concat(LocalRaidEffectCoinModule.Routes())
            .Concat(LocalTeleportModule.Routes())
            .Concat(LocalPlayerMailModule.Routes())
            .Concat(LocalFateExchangeModule.Routes())
            .Select(LocalClassChangeModule.WithReplacementState).Concat(new LocalClassChangeModule(quests).Routes())
            .Select(LocalGoldExpansionModule.WithState).Concat(LocalGoldExpansionModule.Routes())
            .Concat(LocalClientReportModule.Routes())
            .Concat(LocalInformNoticeModule.Routes())
            .Concat(LocalClient100HandshakeModule.Routes());
        routes=new LocalQuestQuestionModule(quests).Routes(routes);
        routes=LocalCommunicatorModule.Routes(routes);
        routes=new LocalVideoCommunicationModule(quests).Routes(routes);
        routes=LocalArcadeModule.Routes(routes);
        routes=LocalOculusModule.Routes(routes,services.GetRequiredService<ILocalOculusCatalog>());
        if(raidLobbies)routes=LocalRaidModule.Routes(routes,services.GetRequiredService<LocalRaidRecruitDelivery>());
        routes=new LocalQuestTicketModule(quests).Routes(routes);
        routes=new LocalLevel100CapsuleModule(quests).Routes(routes);
        routes=LocalWeiyangModule.Routes(routes);
        routes=LocalExpertJobModule.Routes(routes,services.GetRequiredService<ILocalExpertJobCatalog>(),ids=>services.GetRequiredService<LocalEquipmentCraftCatalog>().Prepare(ids),ids=>
        {
            var prepared=ids.ToArray();services.GetRequiredService<LocalExpertJobCatalog>().PrepareDisassembly(prepared);
            services.GetRequiredService<LocalCommerceCatalog>().PreheatItems(prepared);
        },quests:quests);
        routes=LocalFatigueItemModule.Routes(routes);
        routes=LocalRuneReconfigurationModule.Routes(routes);
        routes=routes.Concat(LocalRuneSynthesisModule.Routes());
        routes=LocalWatcherGaugeBoxModule.Routes(routes);
        routes=LocalMileageModule.Routes(routes);
        routes=LocalAvatarDyeModule.Routes(routes);
        routes=AddEquipmentAndAvatarRoutes(routes,services);
        routes=LocalPetHatchModule.Routes(routes);
        routes=LocalCharacterRenameModule.Routes(routes);
        routes=LocalPetRenameModule.Routes(routes);
        routes=LocalDisguiseModule.Routes(routes);
        routes=new LocalExperienceItemModule(services.GetRequiredService<LocalPvfItemTemplates>(),quests).Routes(routes);
        routes=routes.Concat(new LocalLevelTicketModule(quests).Routes());
        // Random-box asset projections participate in the same ordering gate as paired stall settlements.
        routes=routes.Concat(LocalRandomBoxModule.Routes());
        if(delegatedCombat)routes=AddDungeonCombatRoutes(routes,quests);
        routes=LocalRevivalModule.Routes(routes,quests,services.GetRequiredService<ILocalOculusCatalog>()).Concat(new LocalGmModule(services.GetRequiredService<LocalGmPolicy>(),
            quests,services.GetRequiredService<LocalPvfItemTemplates>(),services.GetRequiredService<LocalPlayerMailPolicy>(),
            services.GetRequiredService<LocalCommerceCatalog>(),services.GetRequiredService<LocalCashAvatarCatalog>(),services.GetRequiredService<LocalGmApcCatalog>(),
            services.GetRequiredService<LocalEquipmentCraftCatalog>()).Routes());
        routes=LocalAncientHeroLuckyBoxModule.Routes(routes);
        routes=LocalBattlePassModule.Routes(LocalPremiumModule.Routes(routes),()=>services.GetRequiredService<LocalCommerceCatalog>().BattlePass);
        routes=LocalAutomaticRepairModule.Routes(routes);
        routes=LocalCharacterServiceModule.Routes(LocalHpMpModule.Routes(routes.Concat(LocalSevenBuffModule.Routes())));
        routes=LocalCrystalContractModule.Routes(routes);
        routes=LocalCollectBoxModule.Routes(routes,services.GetRequiredService<ILocalCollectBoxes>());
        routes=LocalWeaponRentalModule.Routes(routes);
        routes=LocalBuffRegistrationModule.Routes(routes);
        routes=LocalAuraSkinModule.PetUseRoutes(routes,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet);
        routes=routes.Concat(LocalUniqueAvatarActionModule.Routes(services.GetRequiredService<LocalUniqueAvatarActionCatalog>().Prepare));
        routes = LocalFateModule.Routes(routes, services.GetRequiredService<ILocalFateCatalog>(),
            services.GetRequiredService<LocalCommerceCatalog>().BattlePassSchedule);
        routes = LocalFateBoxModule.Routes(routes, services.GetRequiredService<ILocalFateCatalog>(),
            services.GetRequiredService<ILocalFateRewardBoxCatalog>());
        routes = LocalCommerceModule.WithCatalog(routes, services.GetRequiredService<ILocalCommerceCatalog>());
        routes = LocalPetCareModule.Routes(routes, services.GetRequiredService<LocalCommerceCatalog>().PetCare);
        routes = LocalInventoryAcquisitionModule.Routes(routes);
        routes=LocalMidsummer2021Module.Routes(routes);
        routes=LocalDamageFontModule.Routes(routes);
        routes=routes.Concat(LocalAuraEmblemMoveModule.Routes(services.GetRequiredService<LocalAuraEmblemMoveCatalog>().Prepare));
        routes=LocalEpicDesignModule.Routes(routes,services.GetRequiredService<LocalEpicDesignCatalog>().Prepare);
        routes=LocalBackgroundModule.Routes(routes);
        routes=AddSocialRoutes(routes,services,delegatedCombat,raidLobbies);
        return services.GetRequiredService<LocalExpertJobShopModule>().Routes(services.GetRequiredService<LocalPlayerTradeModule>().Routes(
            services.GetRequiredService<LocalCrossAccountMailModule>().Routes(LocalTutorialModule.Routes(routes,questModule))));
    }

    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AddEquipmentAndAvatarRoutes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes, IServiceProvider services)
    {
        routes=routes.Concat(LocalContainerCouponModule.Routes());
        routes=routes.Concat(LocalCargoTransportModule.Routes(ids=>services.GetRequiredService<LocalCargoTransportCatalog>().Prepare(ids)));
        routes=LocalQualityBoxModule.Routes(routes);
        routes=LocalAvatarAbilityChangeModule.Routes(routes,ids=>services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges.Prepare(ids));
        routes=LocalEquipmentDurabilityModule.Routes(routes);
        routes=routes.Concat(LocalAuraSkinModule.Routes(services.GetRequiredService<LocalAuraSkinCatalog>().Prepare,services.GetRequiredService<LocalAuraSkinCatalog>().PreparePet));
        routes=LocalAvatarConversionModule.Routes(routes,services.GetRequiredService<LocalAvatarConversionCatalog>().Prepare);
        routes=LocalPetEvolutionModule.Routes(routes,services.GetRequiredService<LocalPetEvolutionCatalog>(),services.GetService<ILocalAssetsStore>());
        routes=routes.Concat(LocalAvatarCompoundModule.Routes(services.GetRequiredService<LocalAvatarCompoundCatalog>().Prepare,services.GetRequiredService<LocalAvatarCompoundCatalog>().PrepareMemory));
        routes=routes.Concat(LocalAbsoluteAvatarModule.Routes(services.GetRequiredService<LocalAbsoluteAvatarCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDisassemblyModule.Routes(services.GetRequiredService<LocalAvatarDisassemblyCatalog>().Prepare));
        routes=routes.Concat(LocalAvatarDrillModule.Routes(services.GetRequiredService<LocalAvatarDrillCatalog>().Prepare));
        routes=routes.Concat(LocalEmblemModule.Routes());
        routes=routes.Concat(LocalMedalGemModule.Routes());
        routes=routes.Concat(LocalEmblemUpgradeModule.Routes()).Concat(LocalCardUpgradeModule.Routes());
        routes=routes.Concat(LocalEmblemCompoundModule.Routes(services.GetRequiredService<LocalEmblemCompoundCatalog>().Prepare));
        routes=routes.Select(x=>LocalUniqueAvatarModule.WithGauge(x,services.GetRequiredService<ILocalAssetsStore>())).Concat(LocalUniqueAvatarModule.Routes(services.GetRequiredService<LocalUniqueAvatarCatalog>().Prepare));
        return LocalPrionBuffModule.Routes(routes);
    }

    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AddDungeonCombatRoutes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes, ILocalQuestCatalog quests)
    {
        routes=LocalDungeonCombatModule.Routes(routes,quests);
        routes=LocalDungeonDropsModule.Routes(routes);
        routes=LocalDungeonSettlementModule.Routes(routes);
        routes=LocalTournamentModule.Routes(routes);
        routes=LocalRubyTreasureModule.Routes(routes);
        routes=LocalDungeonSpecialRewardsModule.Routes(routes);
        return LocalAbaddonModule.Routes(routes);
    }

    private static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AddSocialRoutes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,IServiceProvider services,bool delegatedCombat,bool raidLobbies)
    {
        routes=routes.Concat(new LocalChatModule(services.GetRequiredService<LocalPartyWorld>(),
            services.GetRequiredService<ILocalGuildStore>(),services.GetRequiredService<LocalEntryOptions>().LinkedMegaphonesEnabled).Routes());
        routes=services.GetRequiredService<LocalAuctionModule>().Routes(routes);
        routes=routes.Concat(LocalGuildModule.Routes());
        routes=routes.Concat(LocalGuildServicesModule.Routes());
        routes=services.GetRequiredService<LocalGuildLifecycleModule>().Routes(routes.Concat(LocalGuildCargoModule.Routes()));
        routes=services.GetRequiredService<LocalGuildCreationModule>().Routes(routes);
        routes=LocalGuildGrowthModule.Routes(routes);
        if(delegatedCombat)routes=services.GetRequiredService<LocalGuildDungeonModule>().Routes(routes);
        if(raidLobbies)routes=services.GetRequiredService<LocalRaidBiddingModule>().Routes(services.GetRequiredService<LocalRaidRewardsModule>().Routes(
            services.GetRequiredService<LocalRaidRecruitDelivery>().Routes(services.GetRequiredService<LocalRaidSharedModule>().Routes(routes))));
        return routes;
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> CreateClient110BridgeRoutes(
        IServiceProvider services,
        bool raidLobbies)
    {
        var quests110 = services.GetService<ILocalQuestCatalog>();
        var commerce110 = services.GetService<ILocalCommerceCatalog>();
        var commerceConcrete110 = services.GetService<LocalCommerceCatalog>();
        var battlePass110 = commerceConcrete110 is null ? (Func<LocalBattlePassDefinition?>?)null : () => commerceConcrete110.BattlePass;
        var fate110 = services.GetService<ILocalFateCatalog>();
        var fateRewards110 = services.GetService<ILocalFateRewardBoxCatalog>();
        var collectBoxes110 = services.GetService<ILocalCollectBoxes>();
        var festival110 = services.GetService<Client110FestivalCatalog>()
            ?? Client110FestivalCatalog.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "Data", "110CN"));
        var pvf110 = services.GetService<LocalPvfItemTemplates>();
        var itemTemplates110 = services.GetService<ILocalItemTemplates>();
        var legionBakal110 = services.GetService<Client110LegionBakalCatalog>() ?? Client110LegionBakalCatalog.Default;
        var bakalOptions110 = services.GetService<Client110BakalRaidOptions>()
            ?? new Client110BakalRaidOptions(
                StrictGates: false,
                CustomRewardPool: legionBakal110.BakalRaid.BasicFlipRewardPool
                    .Concat(legionBakal110.BakalRaid.SpecialFlipRewardPool)
                    .Append(legionBakal110.BakalRaid.HardModeBonusRewardItemId)
                    .ToArray(),
                ItemTemplates: itemTemplates110,
                PrepareItems: pvf110 is null ? null : ids => _ = pvf110.Prepare(ids),
                EquipmentRewards: legionBakal110.EquipmentRewards,
                StartCountdownSeconds: 3,
                EndRaidOnPalaceClear: false,
                EventDrivenEndingEnabled: true);
        var bakalCoordinator110 = services.GetService<Client110BakalRaidModule.Client110BakalRaidCoordinator>()
            ?? new Client110BakalRaidModule.Client110BakalRaidCoordinator(bakalOptions110, parties: services.GetService<LocalPartyWorld>());
        Func<DateTimeOffset> clock110 = static () => DateTimeOffset.UtcNow;

        var builder = new RouteTableBuilder();

        bool unlockSpecialChannelQuests110 = !bakalOptions110.StrictGates;

        // 1. Base local entry routes
        builder.AddRangeUnique(services.GetRequiredService<LocalEntryModule>().Routes(client110Bridge: true), "LocalEntry");

        // 2. 110CN assets, skills, special assets (avatar/pet/artifact/talisman/weiyang jade), and mailbox routes
        var cloneCatalog110 = services.GetService<LocalAvatarCloneCatalog>();
        builder.AddRangeUnique(
            Client110AssetsSkillsModule.CommandRoutes(quests110, prepareClones: cloneCatalog110 is null ? null : cloneCatalog110.Prepare,
                unlockSpecialChannelQuests: unlockSpecialChannelQuests110),
            "Client110AssetsSkills");

        // 3. 110CN quests, NPC shop, and class-change routes (explicitly replaces LocalEntry C31)
        var expertJobs110 = services.GetService<ILocalExpertJobCatalog>();
        if (quests110 is not null)
        {
            foreach (var kvp in Client110QuestsCommerceModule.BuildCommandHandlers(quests110, unlockSpecialChannelQuests110, expertJobs110))
            {
                var key = RouteTableBuilder.GameKey(kvp.Key);
                if (kvp.Key == LocalEntryPackets.QuestAcceptOpcode)
                    builder.Replace(key, kvp.Value, "Client110QuestsCommerce", expectedPreviousOwner: "LocalEntry");
                else
                    builder.AddUnique(key, kvp.Value, "Client110QuestsCommerce");
            }
        }

        // 4. 110CN CERA mall, gift boxes, cargo, and Battle Pass routes
        var mallParts = Client110MallGiftModule.CreateBridgeParts(commerce110, battlePass110, fate110, fateRewards110, clock110,
            quests110, unlockSpecialChannelQuests110);
        builder.WrapOrAdd(RouteTableBuilder.GameKey(Client110MallGiftPackets.CeraQueryOpcode), Client110MallGiftModule.WrapCeraQuery, "Client110MallGift");
        builder.WrapOrAdd(
            RouteTableBuilder.GameKey(Client110MallGiftPackets.ItemActionOpcode),
            fallback => Client110MallGiftModule.WrapItemAction(fallback, battlePass110, clock110),
            "Client110MallGift");
        foreach (var kvp in mallParts.Commands)
        {
            var key = RouteTableBuilder.GameKey(kvp.Key);
            if (kvp.Key == Client110MallGiftPackets.GiftBoxUseOpcode && quests110 is not null)
                builder.Replace(key, kvp.Value, "Client110MallGift", expectedPreviousOwner: "Client110QuestsCommerce");
            else
                builder.AddUnique(key, kvp.Value, "Client110MallGift");
        }

        // 5. 110CN festival catalog, collect boxes, craft, and unified C507/C510 (explicitly owns C507 & C510)
        var craftCatalog110 = services.GetService<LocalEquipmentCraftCatalog>();
        Action<IEnumerable<uint>>? prepareCraft110 = craftCatalog110 is null && pvf110 is null
            ? null
            : ids =>
            {
                var prepared = ids.ToArray();
                craftCatalog110?.Prepare(prepared);
                pvf110?.Prepare(prepared);
            };
        var monsterCollectionSupport110 = services.GetService<Client110MonsterCollectionSupport>();
        var monsterCollectionLoader110 = monsterCollectionSupport110?.Loader;
        var monsterCollectionCatalog110 = monsterCollectionSupport110?.Catalog;
        var skinStorageStore110 = services.GetService<IClient110SkinStorageStore>();
        var skinStorageCatalog110 = services.GetService<IClient110SkinStorageCatalog>();
        var attendanceCatalog110 = services.GetService<Client110AttendanceEventsSupport>()?.Catalog;
        var growthSupportCatalog110 = services.GetService<Client110GrowthSupportSupport>()?.Catalog;
        var nightmareCloisterCatalog110 = services.GetService<Client110NightmareCloisterSupport>()?.Catalog;
        var nightmareCloisterRuns110 = services.GetService<Client110NightmareCloisterRunRegistry>();
        var chnWeeklyMissionCatalog110 = services.GetService<Client110ChnWeeklyMissionSupport>()?.Catalog;
        var festivalCommands = Client110FestivalItemsModule.BuildCommandHandlers(
            festival110, collectBoxes110, clock110, battlePass110, commerce110, quests110, unlockSpecialChannelQuests110,
            experienceItems: pvf110,
            prepareCraft: prepareCraft110,
            battlePassExpCatalog: services.GetService<ILocalBattlePassExperienceItemCatalog>(),
            backgroundCatalog: services.GetService<ILocalBackgroundCatalog>(),
            epicOptionCrystalHandler: Client110GrowthModule.HandleCrystalAction507Async,
            prepareAvatarConversion: services.GetService<LocalAvatarConversionCatalog>() is { } avatarConversion110 ? avatarConversion110.Prepare : null,
            preparePetSkin: services.GetService<LocalAuraSkinCatalog>() is { } petSkin110 ? petSkin110.PreparePet : null,
            monsterCollectionCatalog: monsterCollectionCatalog110,
            skinStorageEnabled: skinStorageStore110 is not null,
            attendanceCatalog: attendanceCatalog110,
            preparePetEvolution: services.GetService<LocalPetEvolutionCatalog>() is { } petEvo110 ? petEvo110.PrepareAny : null,
            growthSupportCatalog: growthSupportCatalog110,
            nightmareCloisterCatalog: nightmareCloisterCatalog110,
            chnWeeklyMissionCatalog: chnWeeklyMissionCatalog110,
            expertJobs: expertJobs110,
            disguises: services.GetService<LocalDisguiseCatalog>(),
            prepareEpicDesign: services.GetService<LocalEpicDesignCatalog>() is { } epicDesign110 ? epicDesign110.Prepare : null,
            ridingPotions: services.GetService<LocalPvfItemTemplates>() is { } ridingTemplates110 ? ridingTemplates110.FindRidingPotion : null);
        var festivalProjector = Client110FestivalItemsModule.CreateEntryProjector(festival110, collectBoxes110, clock110, battlePass110);
        foreach (var kvp in festivalCommands)
        {
            var key = RouteTableBuilder.GameKey(kvp.Key);
            if (kvp.Key is Client110FestivalItemsPackets.ItemActionOpcode or Client110FestivalItemsPackets.CashPackageOpenOpcode)
                builder.Replace(key, kvp.Value, "Client110FestivalItems", expectedPreviousOwner: "Client110MallGift");
            else
                builder.AddUnique(key, kvp.Value, "Client110FestivalItems");
        }
        if (services.GetService<LocalAuraSkinCatalog>() is { } auraSkin110)
        {
            builder.AddRangeUnique(LocalAuraSkinModule.Routes(auraSkin110.Prepare, auraSkin110.PreparePet), "LocalAuraSkin");
            builder.Wrap(RouteTableBuilder.GameKey(LocalAuraSkinPackets.Opcode), LocalSessionProjectionGate.Serialize);
        }
        var cargoTransportCatalog110 = services.GetService<LocalCargoTransportCatalog>();
        builder.AddRangeUnique(
            Client110CargoTransportModule.Routes(
                cargoTransportCatalog110 is null ? null : ids => cargoTransportCatalog110.Prepare(ids)),
            "Client110CargoTransport");
        builder.Wrap(RouteTableBuilder.GameKey(Client110CargoTransportPackets.Opcode), LocalSessionProjectionGate.Serialize);
        if (services.GetService<LocalClient110WorkshopCatalog>() is { } workshop110)
        {
            builder.AddRangeUnique(Client110RecipeEnchantModule.Routes(workshop110), "Client110RecipeEnchant");
            builder.Wrap(RouteTableBuilder.GameKey(Client110RecipeEnchantPackets.RecipeOpcode), LocalSessionProjectionGate.Serialize);
            builder.Wrap(RouteTableBuilder.GameKey(Client110RecipeEnchantPackets.PortableEnchantOpcode), LocalSessionProjectionGate.Serialize);
        }
        foreach (var kvp in Client110ConsumablesModule.BuildCommandHandlers(services))
            builder.AddUnique(RouteTableBuilder.GameKey(kvp.Key), kvp.Value, "Client110Consumables");
        if (services.GetService<LocalAuraEmblemMoveCatalog>() is { } auraEmblemMove110)
            builder.AddRangeUnique(LocalAuraEmblemMoveModule.Routes110(auraEmblemMove110.Prepare), "LocalAuraEmblemMove");
        if (expertJobs110 is not null)
        {
            var expertCatalogConcrete110 = services.GetService<LocalExpertJobCatalog>();
            Action<IEnumerable<uint>>? prepareExpertDisassembly110 = expertCatalogConcrete110 is null && commerceConcrete110 is null
                ? null
                : ids =>
                {
                    var prepared = ids.ToArray();
                    expertCatalogConcrete110?.PrepareDisassembly(prepared);
                    commerceConcrete110?.PreheatItems(prepared);
                };
            builder.AddRangeUnique(
                LocalExpertJobModule.CommandRoutes(
                    expertJobs110,
                    prepareEquipment: craftCatalog110 is null ? null : ids => craftCatalog110.Prepare(ids),
                    prepareDisassembly: prepareExpertDisassembly110,
                    quests: quests110,
                    unlockSpecialChannelQuests: unlockSpecialChannelQuests110),
                "LocalExpertJob");
        }
        foreach (var kvp in Client110GrowthModule.BuildCommandHandlers(battlePass110))
            builder.AddUnique(RouteTableBuilder.GameKey(kvp.Key), kvp.Value, "Client110Growth");
        var returnCatalog = services.GetService<Client110ReturnSupport>()?.Catalog;
        var achievements = services.GetService<Client110AchievementSupport>()?.Catalog;
        var achievementStore = achievements is not null ? services.GetService<IClient110AchievementStore>() : null;
        if (achievements is not null && achievementStore is not null)
            builder.AddUnique(RouteTableBuilder.GameKey(Client110AchievementPackets.RequestOpcode),
                LocalSessionProjectionGate.Serialize(new Client110AchievementModule(achievements, returnCatalog)),
                "Client110Achievement");
        var mainMission = services.GetService<Client110MainMissionSupport>()?.Catalog;
        if (mainMission is not null)
            builder.AddUnique(RouteTableBuilder.GameKey(Client110MainMissionPackets.Command),
                Client110MainMissionModule.Handler(mainMission, returnCatalog), "Client110MainMission");
        if (returnCatalog is not null)
            builder.AddUnique(RouteTableBuilder.GameKey(Client110ReturnPackets.Opcode),
                Client110ReturnModule.CommandHandler(returnCatalog, services.GetService<Client110GuildStateStore>(),
                    services.GetService<ILocalGuildStore>()), "Client110Return");
        if (attendanceCatalog110 is not null || growthSupportCatalog110 is not null)
        {
            builder.AddRangeUnique(
                Client110AttendanceEventsModule.CommandRoutes(
                    attendanceCatalog110 ?? Client110AttendanceEventCatalogData.Empty,
                    festival110, battlePass110, clock110, growthSupportCatalog110),
                "Client110AttendanceEvents");
        }
        builder.AddRangeUnique(
            Client110AccountFlagModule.Routes(services.GetService<Client110AccountFlagCatalog>()),
            "Client110AccountFlag");
        if (quests110 is not null && services.GetService<LocalEntryModule>()?.AdventureDirectory is { } adventureDirectory110)
            builder.AddRangeUnique(LocalAdventureEconomyModule.Routes(adventureDirectory110, quests110), "LocalAdventureEconomy");
        var advCollectionStore = services.GetService<Client110AdventureCollectionSupport>()?.Catalog is not null
            ? services.GetService<IClient110AdventureCollectionStore>()
            : null;
        if (advCollectionStore is not null)
            builder.AddRangeUnique(Client110AdventureCollectionModule.Routes(quests110), "Client110AdventureCollection");
        var monsterCollectionStore110 = monsterCollectionCatalog110 is not null
            ? services.GetService<IClient110MonsterCollectionStore>()
            : null;
        if (monsterCollectionStore110 is not null)
            builder.AddRangeUnique(Client110MonsterCollectionModule.Routes(monsterCollectionCatalog110), "Client110MonsterCollection");
        var itemDictBookmarkStore110 = services.GetService<IClient110ItemDictionaryBookmarkStore>();
        if (itemDictBookmarkStore110 is not null)
            builder.AddRangeUnique(Client110ItemDictionaryBookmarkModule.Routes(), "Client110ItemDictionaryBookmark");
        bool aradGabrielEnabled = services.GetService<LocalAradGabrielSupport>()?.Catalog is { Enabled: true }
            && services.GetService<ILocalAradGabrielStore>() is not null;
        if (services.GetService<LocalEntryModule>()?.AdventureDirectory is { } aradDirectory110
            && services.GetService<LocalAradRuntimeCatalog>() is { } aradRuntime110
            && services.GetService<LocalAradConquestCatalog>() is { } aradConquest110)
        {
            var flagCatalog110 = services.GetService<Client110AccountFlagCatalog>();
            builder.AddRangeUnique(LocalAradRuntimeModule.Routes(aradDirectory110, aradRuntime110, aradConquest110,
                client110: true, flagCatalog: flagCatalog110, gabrielEnabled: aradGabrielEnabled), "Client110AradRuntime");
            if (services.GetService<LocalAradEconomyCatalog>() is { } aradEconomy110
                && services.GetService<ILocalAradRosterProvider>() is { } aradRoster110)
            {
                builder.AddRangeUnique(LocalAradEconomyModule.Routes(aradDirectory110, aradEconomy110,
                    account => aradRoster110.Freeze(account).Build, flagCatalog110), "Client110AradEconomy");
                builder.AddRangeUnique(LocalAradPresetModule.Routes(aradRoster110), "Client110AradPreset");
            }
            builder.AddRangeUnique(LocalAradConquestModule.Routes(aradConquest110), "Client110AradConquest");
            if (aradGabrielEnabled)
                builder.AddRangeUnique(LocalAradGabrielModule.Routes(flagCatalog110), "Client110AradGabriel");
        }
        builder.ApplyAdapter(LocalAncientHeroLuckyBoxModule.Routes, "LocalAncientHeroLuckyBox");
        if (skinStorageStore110 is not null)
        {
            foreach (var kvp in Client110SkinStorageModule.BuildCommandRoutes(skinStorageCatalog110))
                builder.AddUnique(RouteTableBuilder.GameKey(kvp.Key), kvp.Value, "Client110SkinStorage");
        }
        else
        {
            builder.AddUnique(RouteTableBuilder.GameKey(LocalDamageFontPackets.ApplyOpcode), LocalDamageFontModule.CreateSelectHandler(), "LocalDamageFont");
        }
        builder.AddUnique(RouteTableBuilder.GameKey(LocalBackgroundPackets.SelectOpcode), LocalBackgroundModule.CreateSelectionHandler(), "LocalBackground");
        builder.Wrap(RouteTableBuilder.GameKey(LocalEntryPackets.ListOpcode), LocalBackgroundModule.WrapCharacterList);
        if (services.GetService<LocalAbsoluteAvatarCatalog>() is { } absoluteAvatar110)
            builder.AddRangeUnique(LocalAbsoluteAvatarModule.Routes(absoluteAvatar110.Prepare, client110: true), "Client110AbsoluteAvatar");

        // 6. 110CN solo dungeon flow, combat, revival, settlement, mechanics, and town-recovery wrappers
        if (services.GetService<PvfResourceProvider>() is { } pvfProvider110)
        {
            var avatarGrades110 = new Client110AvatarGradeCatalog(pvfProvider110);
            Client110AvatarAutoPickup.GradeLookup = avatarGrades110.GetGrade;
        }
        Client110AvatarAutoPickup.PartyCoordinator = services.GetService<LocalPartyDungeonCoordinator>();
        var dungeonEntryReplaced = new HashSet<ushort>(Client110DungeonModule.EntryReplacedOpcodes);
        foreach (var route in Client110DungeonModule.CommandRoutes(quests110, monsterCollectionStore110 is not null ? monsterCollectionLoader110 : null))
        {
            if (dungeonEntryReplaced.Contains(route.Key.Opcode))
                builder.Replace(route.Key, route.Value, "Client110Dungeon", expectedPreviousOwner: "LocalEntry");
            else
                builder.AddUnique(route.Key, route.Value, "Client110Dungeon");
        }
        builder.WrapManyGame([35, 623, 36, 1418], inner => Client110DungeonModule.WrapTownRecovery(inner, quests110, unlockSpecialChannelQuests110));
        builder.Wrap(RouteTableBuilder.GameKey(191), LocalSessionProjectionGate.Serialize);
        builder.Wrap(RouteTableBuilder.GameKey(LocalEntryPackets.SelectOpcode), Client110DungeonModule.WrapSpecialRewardEntry);
        builder.ApplyAdapter(LocalTournamentModule.Routes, "LocalTournament");
        builder.ApplyAdapter(LocalArcadeModule.Routes, "LocalArcade");
        builder.ApplyAdapter(routes => LocalPrionBuffModule.Routes(routes, TimeProvider.System), "LocalPrionBuff");
        builder.AddRangeUnique(LocalRaidEffectCoinModule.Routes(), "LocalRaidEffectCoin");

        // 7. 110CN Legion & Pre-Bakal (81/83/84/91)
        var parties110 = services.GetService<LocalPartyWorld>();
        Func<RouteContext, ushort, uint, CancellationToken, ValueTask>? onGrowthContentCleared110 =
            growthSupportCatalog110 is not null
                ? (ctx, seq, dgnId, ct) => Client110GrowthSupportModule.RecordDungeonClearAsync(
                    ctx, seq, dgnId, growthSupportCatalog110, festival110, clock110, includeProperMonsterKills: false, ct)
                : null;
        var restaurantStore = festival110.GetActiveEventIds().Contains(Client110DumplingHouseState.EventId)
            ? services.GetService<IClient110DumplingHouseStore>() : null;
        bakalCoordinator110.DumplingHouse = restaurantStore;
        if (onGrowthContentCleared110 is not null)
            bakalCoordinator110.OnRaidClearedMember = onGrowthContentCleared110;
        builder.ApplyAdapter(
            routes => Client110LegionPreBakalModule.Routes(
                routes,
                legionBakal110,
                strictGates: bakalOptions110.StrictGates,
                rewardGranter: null,
                itemTemplates: itemTemplates110,
                prepareItems: pvf110 is null ? null : ids => _ = pvf110.Prepare(ids),
                extraOpenEventIds: festival110?.GetActiveEventIds(),
                parties: parties110,
                preBakalStartCountdownMs: 6000,
                battlePass: battlePass110,
                onContentCleared: onGrowthContentCleared110, dumplings: restaurantStore),
            "Client110LegionPreBakal");

        // 8. Ruby Treasure, Weiyang, Oculus + 110CN M1 Advanced Dungeons (ch88) & M2 Noblesse Code (ch80)
        // Mounted AFTER LocalOculus so M1 cleanly intercepts C1735 only when a 110CN semi-raid is active and passes through otherwise.
        builder.ApplyAdapter(LocalRubyTreasureModule.Routes, "LocalRubyTreasure");
        builder.ApplyAdapter(routes => LocalWeiyangModule.Routes(routes, includeClient110Funding: true, parties: parties110), "LocalWeiyang");
        if (services.GetService<LocalGuildDungeonModule>() is { } sharedCombat110)
            builder.ApplyAdapter(sharedCombat110.Client110SharedCombatRoutes, "LocalGuildDungeon");
        if (services.GetService<ILocalOculusCatalog>() is { } oculus110)
            builder.ApplyAdapter(routes => LocalOculusModule.Routes(routes, oculus110), "LocalOculus");
        var advStore110 = services.GetService<IClient110AdvancedDungeonStore>();
        Client110DungeonModule.AdvancedDungeonStore = advStore110;
        Client110DungeonModule.AdvancedDungeonClock = clock110;
        if (services.GetService<PvfResourceProvider>() is { } higherTicketPvf110)
            Client110EndgameEntryCostHelper.ConfigureTicketCatalog(Client110HigherDungeonTicketCatalog.Prepare(higherTicketPvf110));
        builder.ApplyAdapter(
            routes => Client110AdvancedDungeonModule.Routes(
                routes,
                clock110,
                itemTemplates: itemTemplates110,
                prepareItems: pvf110 is null ? null : ids => _ = pvf110.Prepare(ids),
                parties: services.GetService<LocalPartyWorld>(),
                equipmentPool: bakalOptions110.EquipmentRewards,
                partyDungeons: services.GetService<LocalPartyDungeonCoordinator>(),
                advancedStore: advStore110,
                startCountdownMs: 3000),
            "Client110AdvancedDungeon");
        builder.ApplyAdapter(
            routes => Client110ElvenmereModule.Routes(
                routes,
                clock110,
                itemTemplates: itemTemplates110,
                prepareItems: pvf110 is null ? null : ids => _ = pvf110.Prepare(ids),
                advancedStore: advStore110,
                quests: quests110),
            "Client110Elvenmere");
        builder.ApplyAdapter(
            routes => Client110NoblesseCodeModule.Routes(
                routes,
                clock110,
                itemTemplates: itemTemplates110,
                prepareItems: pvf110 is null ? null : ids => _ = pvf110.Prepare(ids),
                equipmentPool: bakalOptions110.EquipmentRewards,
                advancedStore: advStore110),
            "Client110NoblesseCode");
        builder.WrapManyGame([12, 1719, 1735, 1736, 1875, 1782, 1783, 1784, 1822, 1823, 1891], LocalSessionProjectionGate.Serialize);

        // 9. Raid lobby foundation (when enabled) mounted BEFORE Bakal so Bakal wraps shared raid opcodes cleanly
        var raidDelivery110 = raidLobbies ? services.GetService<LocalRaidRecruitDelivery>() : null;
        var raids110 = raidLobbies ? services.GetService<LocalRaidRecruiting>() : null;
        if (raidDelivery110 is not null)
            builder.ApplyAdapter(routes => LocalRaidModule.Routes(routes, raidDelivery110), "LocalRaid");

        // 10. 110CN Bakal Raid (wraps LocalRaid shared opcodes when present; C120/C143 handled by Client110EntrySyncPipeline)
        Client110BakalRaidModule.RegisterRoutes(builder, bakalCoordinator110, includeEntrySyncWrapped: false);

        // 11. 110CN social chat (with GM bridge, party, guild, megaphone), guild core (no guild dungeon), auction, visibility, telemetry & handshakes
        Action<uint>? prepareGmItem110 = pvf110 is null
            ? null
            : id =>
            {
                pvf110.Prepare([id]);
                pvf110.PrepareGm(id);
            };
        var gmBridge110 = services.GetService<LocalGmPolicy>() is { } gmPolicy110
            ? new Client110GmBridge(gmPolicy110, quests110, prepareGmItem110, unlockSpecialChannelQuests110)
            : null;
        var guilds110 = services.GetService<ILocalGuildStore>();
        builder.AddRangeUnique(
            Client110SocialModule.CommandRoutes(gmBridge110, parties110, guilds110, prepareGmItem110, bakalCoordinator110, raids110),
            "Client110Social");
        builder.AddRangeUnique(LocalUniqueAvatarActionModule.Routes(), "Client110UniqueAvatarAction");
        builder.WrapManyGame([19,1786],
            inner => Client110SocialModule.WrapAvatarAppearance(inner, parties110, bakalCoordinator110, raids110));
        builder.WrapManyGame(
            Client110SocialModule.NonEntryVisibilityOpcodes,
            inner => Client110SocialModule.WrapVisibility(inner, parties110, bakalCoordinator110, raids110));

        var communityStatus110 = new Client110CommunityStatusModule(parties110, guilds110);
        builder.AddUnique(RouteTableBuilder.GameKey(Client110SocialPackets.CommunityStatusOpcode), communityStatus110, "Client110CommunityStatus");
        var acctFriendStore110 = services.GetService<IClient110AccountFriendStore>();
        var accountFriends110 = new Client110AccountFriendModule(acctFriendStore110 ?? new InMemoryClient110AccountFriendStore());
        builder.AddRangeUnique(accountFriends110.Routes(), "Client110AccountFriends");
        var friends110 = new Client110FriendModule(accountFriends110);
        builder.AddRangeUnique(friends110.Routes(), "Client110Friends");
        builder.AddRangeUnique(Client110PacketStatisticsModule.Routes(), "Client110PacketStatistics");

        var guildLifecycle110 = services.GetService<LocalGuildLifecycleModule>();
        builder.AddRangeUnique(LocalGuildModule.Routes(), "LocalGuild");
        builder.AddRangeUnique(LocalGuildServicesModule.Routes(), "LocalGuildServices");
        builder.AddRangeUnique(LocalGuildCargoModule.Routes(), "LocalGuildCargo");
        if (guildLifecycle110 is not null)
            builder.AddRangeUnique(guildLifecycle110.Routes(), "LocalGuildLifecycle");
        if (services.GetService<LocalGuildCreationModule>() is { } guildCreation110)
            builder.ApplyAdapter(guildCreation110.Routes, "LocalGuildCreation");
        builder.ApplyAdapter(LocalGuildGrowthModule.Routes, "LocalGuildGrowth");

        var auction110 = services.GetService<LocalAuctionModule>();
        if (auction110 is not null)
            builder.AddRangeUnique(auction110.CommandRoutes(), "LocalAuction");

        builder.AddRangeUnique(LocalClientReportModule.Routes(), "LocalClientReport");
        builder.AddRangeUnique(LocalClient100HandshakeModule.HandshakeRoutes(), "LocalClient100Handshake");
        builder.AddRangeUnique(
            Client110BridgeModule.Routes(
                includeUdpReport: raidDelivery110 is null,
                includeGuildMembersFallback: false,
                includeBakalCombatReport: false),
            "Client110Bridge");
        builder.AddRangeUnique(new Client110TrainingRoomModule().Routes(), "Client110TrainingRoom");
        var dnlStore110 = services.GetService<IClient110DungeonAndLifeStore>();
        builder.AddRangeUnique(
            new Client110DungeonAndLifeModule(dnlStore110 ?? new InMemoryClient110DungeonAndLifeStore()).Routes(),
            "Client110DungeonAndLife");
        builder.AddRangeUnique(new Client110TitleBookModule().Routes(), "Client110TitleBook");

        var guildExt110 = services.GetService<Client110GuildStateStore>() ?? new Client110GuildStateStore();
        Client110GuildRuntimeBridge.Apply(builder, guildExt110, guilds110);

        // 12. Unified C120 / C143 town entry/bootstrap projection pipeline (exact 7-layer order & gate boundary)
        Client110EntrySyncPipeline.Apply(
            builder,
            quests110,
            commerce110,
            mallParts.EntryProjector,
            festivalProjector,
            bakalCoordinator110,
            unlockSpecialChannelQuests110,
            guildLifecycle110,
            enableAuctionState: auction110 is not null,
            parties: parties110,
            guildExtStore: guildExt110,
            guildStore: guilds110,
            returnCatalog: returnCatalog, achievementEnabled: achievementStore is not null,
            stormCastleAdventureFame: services.GetService<ServerOptions>()?.Client110StormCastleAdventureFame,
            adventureCollectionEnabled: advCollectionStore is not null,
            dungeonAndLifeStore: dnlStore110,
            monsterCollectionCatalog: monsterCollectionStore110 is not null ? monsterCollectionCatalog110 : null,
            itemDictionaryBookmarkEnabled: itemDictBookmarkStore110 is not null,
            skinStorageEnabled: skinStorageStore110 is not null,
            attendanceCatalog: attendanceCatalog110,
            festivalCatalog: festival110,
            battlePass: battlePass110,
            clock: clock110,
            growthSupportCatalog: growthSupportCatalog110,
            expertJobs: expertJobs110,
            elvenmereStore: advStore110);

        builder.WrapManyGame([LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode], friends110.WrapEntry);
        builder.WrapManyGame([LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode], communityStatus110.WrapEntry);
        builder.WrapManyGame([3,7], friends110.WrapDeparture);
        if (attendanceCatalog110 is not null)
        {
            builder.WrapManyGame([3, 7], inner => Client110AttendanceEventsModule.WrapDeparture(inner, clock110));
            builder.WrapManyGame([39, 45, 191], inner => Client110AttendanceEventsModule.WrapDungeonClear(inner, attendanceCatalog110, festival110, clock110));
        }
        if (growthSupportCatalog110 is not null)
        {
            builder.WrapManyGame([5, 6, 7, 8],
                inner => Client110GrowthSupportModule.WrapRosterSync(inner, growthSupportCatalog110, festival110, battlePass110, clock110));
            builder.WrapManyGame([3, 7], inner => Client110GrowthSupportModule.WrapDeparture(inner, clock110));
            builder.WrapManyGame([39, 45, 191], inner => Client110GrowthSupportModule.WrapDungeonClear(inner, growthSupportCatalog110, festival110, clock110));
            builder.WrapManyGame([Client110GrowthPackets.OptionGrowthOpcode, Client110MainMissionPackets.Command],
                inner => Client110GrowthSupportModule.WrapGameplayAction(inner, growthSupportCatalog110, festival110, clock110));
        }
        if (nightmareCloisterCatalog110 is { IsEnabled: true } && nightmareCloisterRuns110 is not null)
        {
            builder.AddRangeUnique(
                Client110NightmareCloisterModule.Routes(nightmareCloisterCatalog110, nightmareCloisterRuns110, clock110),
                "Client110NightmareCloister");
            builder.WrapManyGame([LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode],
                inner => Client110NightmareCloisterModule.WrapEntrySync(inner, nightmareCloisterCatalog110));
            builder.Wrap(RouteTableBuilder.GameKey(36),
                inner => Client110NightmareCloisterModule.WrapTownMove(inner, nightmareCloisterCatalog110));
            builder.WrapManyGame([15, 16, 72],
                inner => Client110NightmareCloisterModule.WrapStartDungeon(inner, nightmareCloisterCatalog110, nightmareCloisterRuns110, clock110));
        }
        if (chnWeeklyMissionCatalog110 is { IsEnabled: true })
        {
            builder.AddRangeUnique(
                Client110ChnWeeklyMissionModule.Routes(chnWeeklyMissionCatalog110, clock110),
                "Client110ChnWeeklyMission");
            builder.WrapManyGame([LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode],
                inner => Client110ChnWeeklyMissionModule.WrapEntrySync(inner, chnWeeklyMissionCatalog110, clock110));
            builder.WrapManyGame([39, 45, 191],
                inner => Client110ChnWeeklyMissionModule.WrapDungeonClear(inner, chnWeeklyMissionCatalog110, clock110));
        }

        // 13. Outer shared-raid runtime/delivery/rewards wrappers (when raid lobbies are active)
        if (raidDelivery110 is not null)
        {
            if (services.GetService<LocalRaidSharedModule>() is { } raidShared110)
                builder.ApplyAdapter(raidShared110.Routes, "LocalRaidShared");
            builder.ApplyAdapter(raidDelivery110.Routes, "LocalRaidRecruitDelivery");
            if (services.GetService<LocalRaidRewardsModule>() is { } raidRewards110)
                builder.ApplyAdapter(raidRewards110.Routes, "LocalRaidRewards");
            if (services.GetService<LocalRaidBiddingModule>() is { } raidBidding110)
                builder.ApplyAdapter(raidBidding110.Routes, "LocalRaidBidding");
        }

        // 14. Outer cross-account mail, face-to-face player trade & expert job stall coordinators (mirrors 100-cap layering)
        if (services.GetService<LocalCrossAccountMailModule>() is { } crossMail110)
            builder.ApplyAdapter(crossMail110.Routes, "LocalCrossAccountMail");
        if (services.GetService<LocalPlayerTradeModule>() is { } playerTrade110)
            builder.ApplyAdapter(playerTrade110.Routes, "LocalPlayerTrade");
        if (services.GetService<LocalExpertJobShopModule>() is { } expertShop110)
            builder.ApplyAdapter(expertShop110.Routes, "LocalExpertJobShop");

        // 15. 110CN BUFF 增益强化登记（C1421 / S1421 / N1360 / N1361）
        builder.ApplyAdapter(routes => LocalBuffRegistrationModule.Routes(routes, clock110), "LocalBuffRegistration");

        // 16. 110CN 宠物饱食度时钟同步（副本 60s 消耗 / 城镇 360s 恢复，下发 10B N103）
        if (services.GetService<LocalCommerceCatalog>()?.PetCare is { } petCare110)
            builder.ApplyAdapter(routes => LocalPetCareModule.Routes(routes, petCare110), "LocalPetCare");

        // 17. 110CN 组队 P2P / :11003 TCP 中继连接服务端仲裁（C2115 -> N2380 / N2381）
        var partyConnectArbitration110 = new Client110PartyConnectArbitrationModule(
            parties110,
            bakalCoordinator110,
            logger: services.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()
                ?.CreateLogger(typeof(Client110PartyConnectArbitrationModule).FullName!),
            raids: raids110);
        builder.AddRangeUnique(partyConnectArbitration110.Routes(), "Client110PartyConnectArbitration");

        if (achievementStore is not null)
            builder.WrapManyGame([Client110QuestPackets.TriggerOpcode, LocalQuestTicketPackets.UseOpcode, 26, 30, 133],
                Client110AchievementModule.AfterTownProgress);
        if (returnCatalog is not null)
            builder.WrapManyGame([19, 23, 26, 29, 35, 36, 46, 133, 507, 1421, 1418,
                LocalAuctionPackets.PurchaseOpcode, LocalAuctionPackets.PartialPurchaseOpcode],
                inner => Client110ReturnModule.AfterAction(inner, returnCatalog));
        if (mainMission is not null)
            builder.WrapManyGame([LocalEntryPackets.SyncOpcode, LocalEntryPackets.BootstrapOpcode, 4,
                    LocalChatPackets.Opcode, LocalChatPackets.LinkedOpcode, 26, 39, 42, 46, 72, 235],
                inner => Client110MainMissionModule.AfterAction(inner, mainMission));
        if (battlePass110 is not null)
            builder.WrapManyGame([15, 16, 26, 33, 34, 39, 45, 46, 64, 80, 191, 205, 272, 507],
                inner => Client110MallGiftModule.WrapBattlePassGameplay(inner, battlePass110, clock110));
        if (restaurantStore is not null)
            builder.ApplyAdapter(routes => Client110DumplingHouseModule.Routes(routes, restaurantStore,
                () => festival110.GetActiveEventIds().Contains(Client110DumplingHouseState.EventId),
                Client110DumplingHouseModule.BuildNativeInfo, clock110,
                (packet, context, token) => Client110DumplingMissionModule.HandleAsync(packet, context, token,
                    Client110DumplingHouseModule.BuildNativeInfo)), "Client110DumplingHouse");
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> finalRoutes = quests110 is not null && commerceConcrete110 is not null
            ? Client110QuestTicketProjection.Routes(builder.Build(), quests110, commerceConcrete110.FindPreparedQuestTicket)
            : builder.Build();
        return growthSupportCatalog110 is not null
            ? Client110GrowthSupportModule.LevelRewardRoutes(finalRoutes, growthSupportCatalog110, festival110, clock110)
            : finalRoutes;
    }
}
