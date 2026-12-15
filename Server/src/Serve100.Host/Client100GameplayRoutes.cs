using Microsoft.Extensions.DependencyInjection;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class Client100GameplayRoutes
{
    internal static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Create(
        IServiceProvider services, bool delegatedCombat, bool raidLobbies)
    {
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
}
