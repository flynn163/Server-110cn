using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Program
{
    internal static ICommandExecutor AccountItemExecutors(IServiceProvider services,ILocalAssetsStore? planningAssets,ICommandExecutor executor)
    {
        // Raid event planners capture writes for the shared transaction. They never handle personal account commands.
        if(planningAssets is not null)return executor;
        var assets=services.GetRequiredService<ILocalAssetsStore>();
        executor=new LocalCharacterRenameExecutor(assets,services.GetRequiredService<ILocalEntryStore>(),
            (ILocalCharacterRenameStore)assets,services.GetRequiredService<LocalPvfCharacterRenameCatalog>(),executor,
            services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalMileageItemExecutor(assets,(ILocalMileageStore)assets,services.GetRequiredService<LocalMileageResources>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalDamageFontExecutor(assets,(ILocalDamageFontStore)assets,services.GetRequiredService<LocalDamageFontCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAuraEmblemMoveExecutor(assets,(ILocalAuraEmblemMoveStore)assets,services.GetRequiredService<LocalAuraEmblemMoveCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalEpicDesignExecutor(assets,(ILocalEpicDesignStore)assets,services.GetRequiredService<LocalEpicDesignCatalog>(),executor);
        if(services.GetService<ServerOptions>() is { Client110BridgeEnabled: true })
            executor=new LocalClient110RecipeEnchantExecutor(assets,executor);
        executor=new LocalBackgroundExecutor((ILocalEntryStore)assets,assets,(ILocalBackgroundStore)assets,services.GetRequiredService<LocalBackgroundResources>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        return executor;
    }

    private static ICommandExecutor GameplayExecutor(IServiceProvider services,bool delegatedCombat,bool raidLobbies=false,ILocalAssetsStore? planningAssets=null,ILocalGuildDungeonStore? planningGuild=null)
    {
        var assets=planningAssets??services.GetRequiredService<ILocalAssetsStore>();
        var guildStore=planningGuild??services.GetRequiredService<ILocalGuildDungeonStore>();
        var quests=services.GetRequiredService<ILocalQuestCatalog>();
        var progression=services.GetRequiredService<ILocalProgressionCatalog>();
        var serverOptions=services.GetService<ServerOptions>();
        var gameplayOptions=services.GetService<LocalEntryOptions>();
        var contentPhase=serverOptions is {Client110BridgeEnabled:true} && gameplayOptions is not null
            ? gameplayOptions.ResolvedContentPhase()
            : LocalContentPhase.Cap110Full;
        ICommandExecutor executor=new LocalEntryExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalCharacterTemplates>(),services.GetRequiredService<ILocalTownRoutes>(),quests,services.GetRequiredService<ILocalOculusCatalog>(),raidLobbies?services.GetRequiredService<ILocalRaidLobbyCatalog>():null,progression,contentPhase:contentPhase);
        var luck=delegatedCombat?services.GetRequiredService<ILocalDungeonDropCatalog>().LuckPolicy:null;
        bool disableOrdinaryCheckpoints=serverOptions is {Client110BridgeEnabled:true,Client110AutoResumeOrdinaryDungeon:false};
        executor=new LocalDungeonExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalDungeonCatalog>(),executor,assets,quests,delegatedCombat,luck,
            services.GetService<ILocalWatcherEquipmentCatalog>(),guildStore:guildStore,guildCatalog:services.GetRequiredService<ILocalGuildDungeonCatalog>(),collectBoxes:services.GetRequiredService<ILocalCollectBoxes>(),
            client110Fame:LocalActorProjection.ResolveClient110Fame,disableOrdinaryCheckpoints:disableOrdinaryCheckpoints,
            itemTemplates:services.GetRequiredService<ILocalItemTemplates>().Get,
            contentPhase:contentPhase);
        if(luck is not null)executor=new LocalDungeonLuckExecutor(assets,luck,executor);
        var growthCatalog=services.GetRequiredService<ILocalClient110GrowthCatalog>();
        LocalAssetsModule.ConfigureClient110GrowthCatalog(growthCatalog);
        if(delegatedCombat)
        {
            executor=new LocalDungeonCombatExecutor(assets,quests,progression,services.GetRequiredService<ILocalDungeonExperienceCatalog>(),
                executor,true,services.GetRequiredService<ILocalDungeonDropCatalog>(),services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,
                materialDrops:services.GetRequiredService<ILocalAwakeningMaterialDropCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
                oculusEquipment:services.GetRequiredService<ILocalOculusBossEquipmentCatalog>(),legacyOculusRewards:true,
                enableServerQuestDropRolls:true,nativeDropOnly:false,
                objectDrops:services.GetRequiredService<ILocalDungeonObjectDropCatalog>(),
                petGrowth:services.GetRequiredService<LocalCommerceCatalog>().PetGrowth,
                raidStages:raidLobbies?services.GetRequiredService<ILocalRaidStageCatalog>():null,
                raidDungeons:raidLobbies?services.GetRequiredService<ILocalRaidDungeonCatalog>():null,
                raidSirocoForms:raidLobbies?services.GetRequiredService<SirocoBossFormSourceBindings>():null,
                operationHopeRewards:services.GetRequiredService<ILocalOperationHopeRewardCatalog>(),
                growth110:growthCatalog);
            executor=new LocalDungeonPickupExecutor(assets,executor,weiyang:services.GetRequiredService<LocalWeiyangGroundRules>());
        }
        executor=new LocalAssetsExecutor(assets,executor,services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<LocalInventorySortCatalog>(),services.GetRequiredService<LocalWeaponRentalCatalog>(),
            legacyRuneResolver:planningAssets is null?services.GetRequiredService<LocalCommerceCatalog>().TryPrepareGmRuneOrTalisman:null);
        executor=new LocalWeiyangInventoryExecutor(assets,executor);
        executor=new LocalLotteryExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor,towns:services.GetRequiredService<ILocalTownRoutes>(),growth110:growthCatalog);
        executor=new LocalQualityBoxExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().QualityBoxes,executor);
        executor=new LocalClient110GrowthExecutor(assets,growthCatalog,executor);
        executor=new LocalCargoTransportExecutor(assets,services.GetRequiredService<ILocalCargoTransportCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        if(services.GetService<ILocalEpicPieceCatalog>() is {} epicBookCraft)
            executor=new LocalEpicBookCraftExecutor(assets,epicBookCraft,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAvatarAbilityChangeExecutor(assets,new LocalAvatarAbilityChangeSkillCatalog(
            services.GetRequiredService<LocalCommerceCatalog>().AvatarAbilityChanges,services.GetRequiredService<ILocalSkillCatalog>()),executor);
        executor=new LocalEquipmentDurabilityExecutor(assets,executor);
        executor=new LocalSpecialAssetsExecutor(assets,executor,services.GetRequiredService<LocalAvatarCloneCatalog>());
        executor=new LocalSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),executor,quests:quests,delegatedCombat:delegatedCombat);
        executor=new LocalDuelTrainingSkillsExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),quests,executor,delegatedCombat);
        executor=new LocalClassChangeExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),progression,executor);
        executor=new LocalClassTicketExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindClassTicket,
            services.GetRequiredService<ILocalSkillCatalog>(),progression,quests,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalQuestsExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalProgressionCatalog>(),services.GetRequiredService<ILocalItemTemplates>().Get,executor,services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalSkillCatalog>(),delegatedCombat,contentPhase:contentPhase);
        executor=new LocalDuelTrainingManualExecutor(assets,quests,services.GetRequiredService<ILocalItemTemplates>().Get,executor,delegatedCombat);
        executor=new LocalQuestAnswerExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalCommunicatorExecutor(assets,services.GetRequiredService<ILocalQuestCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalTeleportExecutor(assets,services.GetRequiredService<ILocalTeleportCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor,contentPhase:contentPhase);
        executor=new LocalQuestTicketExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindQuestTicket,
            (ILocalQuestTicketCatalog)quests,services.GetRequiredService<ILocalSkillCatalog>(),progression,
            services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalLevel100CapsuleExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().FindLevelCapsule,
            services.GetRequiredService<ILocalSkillCatalog>(),progression,services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalCommerceExecutor(assets,services.GetRequiredService<ILocalCommerceCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor,
            services.GetRequiredService<ILocalCashAvatarCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),skills:services.GetRequiredService<ILocalSkillCatalog>(),
            midsummer:services.GetRequiredService<LocalMidsummer2021Catalog>(),growth110:growthCatalog,
            salvageExpert:services.GetRequiredService<ILocalExpertJobCatalog>(),epicPieces:services.GetRequiredService<ILocalEpicPieceCatalog>());
        if(planningAssets is null&&services.GetService<Client110SummerStageRelease>() is {} dualSummer)
            executor=new Client110SummerStageRelease.Executor(assets,dualSummer.Summer,executor);
        executor=new LocalRuneGiftExecutor(assets,services.GetRequiredService<ILocalCommerceCatalog>(),executor);
        executor=new LocalWeiyangCompassBoxExecutor(assets,services.GetRequiredService<ILocalWeiyangCompassBoxCatalog>(),
            services.GetRequiredService<ILocalWeiyangDungeonCatalog>(),services.GetRequiredService<ILocalWeiyangAssetCatalog>(),executor);
        executor=new LocalWeiyangDisjointExecutor(assets,services.GetRequiredService<LocalWeiyangOddPlanner>(),
            services.GetRequiredService<ILocalWeiyangAssetCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),
            services.GetRequiredService<ILocalCommerceCatalog>(),executor);
        executor=new LocalWeiyangOddExecutor(assets,services.GetRequiredService<LocalWeiyangOddPlanner>(),
            services.GetRequiredService<ILocalWeiyangAssetCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalWeiyangCompassCraftExecutor(assets,services.GetRequiredService<ILocalWeiyangDungeonCatalog>(),
            services.GetRequiredService<ILocalWeiyangOddCatalog>(),services.GetRequiredService<ILocalWeiyangAssetCatalog>(),executor);
        executor=new LocalWeiyangEntryExecutor(assets,services.GetRequiredService<ILocalTownRoutes>(),services.GetRequiredService<ILocalWeiyangDungeonCatalog>(),
            services.GetRequiredService<ILocalWeiyangRuntimeCatalog>(),services.GetRequiredService<ILocalWeiyangOddCatalog>(),
            services.GetRequiredService<ILocalWeiyangAssetCatalog>(),executor,delegatedCombat);
        executor=new LocalEquipmentCraftExecutor(assets,services.GetRequiredService<ILocalEquipmentCraftCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),executor,towns:services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalExpertJobExecutor(assets,services.GetRequiredService<ILocalExpertJobCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),services.GetRequiredService<ILocalEquipmentCraftCatalog>(),services.GetRequiredService<ILocalCommerceCatalog>(),executor,growth110:growthCatalog);
        executor=new LocalCargoStageGiftExecutor(assets,services.GetRequiredService<LocalPvfCargoStageGiftCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalContainerCouponExecutor(assets,services.GetRequiredService<LocalPvfContainerCouponCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAvatarDyeExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().AvatarDyes,executor);
        executor=new LocalRuneReconfigurationExecutor(assets,services.GetRequiredService<LocalRuneReconfigurationCatalog>(),executor);
        executor=new LocalRuneSynthesisExecutor(assets,services.GetRequiredService<LocalRuneSynthesisCatalog>(),executor);
        executor=new LocalAuraSkinExecutor(assets,services.GetRequiredService<LocalAuraSkinCatalog>(),executor);
        executor=new LocalAvatarConversionExecutor(assets,services.GetRequiredService<LocalAvatarConversionCatalog>(),executor);
        executor=new LocalPetEvolutionExecutor(assets,services.GetRequiredService<LocalPetEvolutionCatalog>(),executor);
        executor=new LocalAvatarCompoundExecutor(assets,services.GetRequiredService<LocalAvatarCompoundCatalog>(),executor);
        executor=new LocalAbsoluteAvatarExecutor(assets,services.GetRequiredService<LocalAbsoluteAvatarCatalog>(),executor);
        executor=new LocalAvatarDisassemblyExecutor(assets,services.GetRequiredService<LocalAvatarDisassemblyCatalog>(),executor);
        executor=new LocalAvatarDrillExecutor(assets,services.GetRequiredService<LocalAvatarDrillCatalog>(),executor);
        executor=new LocalEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalEmblemCompoundExecutor(assets,services.GetRequiredService<LocalEmblemCompoundCatalog>(),executor);
        executor=new LocalEquipmentEmblemExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        executor=new LocalEquipmentSocketExecutor(assets,services.GetRequiredService<LocalEmblemSocketCatalog>(),executor);
        if(assets is ILocalMedalGemStore medalGemStore)executor=new LocalMedalGemExecutor(assets,medalGemStore,executor);
        executor=new LocalEmblemUpgradeExecutor(assets,services.GetRequiredService<LocalEmblemUpgradeCatalog>(),executor);
        executor=new LocalCardUpgradeExecutor(assets,services.GetRequiredService<LocalCardUpgradeCatalog>(),executor);
        executor=new LocalUniqueAvatarExecutor(assets,services.GetRequiredService<LocalUniqueAvatarCatalog>(),executor);
        executor=new LocalPetHatchExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetHatches,executor);
        executor=new LocalPetRenameExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetRenames,executor);
        executor=new LocalPetEnchantExecutor(assets,services.GetRequiredService<ILocalEquipmentCraftCatalog>(),executor);
        bool isClient110=services.GetService<PvfResourceProvider>()?.BudgetPolicy.IsClient110==true;
        if(isClient110)
            executor=new LocalClient110FriendExecutor(assets,services.GetRequiredService<ILocalClient110FriendDirectory>(),
                services.GetRequiredService<ILocalSocialTransferStore>(),executor);
        System.Collections.Immutable.ImmutableArray<ushort> randomBoxActivities=isClient110
            ?[..LocalServerActivities.Current,(ushort)2636]
            :LocalServerActivities.Current;
        executor=new LocalRandomBoxExecutor(assets,services.GetRequiredService<LocalPvfRandomBoxCatalog>(),executor,activities:randomBoxActivities);
        if(services.GetService<ILocalSewingMachineCatalog>() is {} sewingCatalog)
            executor=new LocalSewingMachineExecutor(assets,sewingCatalog,executor);
        executor=new LocalAncientHeroLuckyBoxExecutor(assets,services.GetRequiredService<LocalPvfAncientHeroLuckyBoxCatalog>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalAutomaticRepairExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>(),executor);
        executor=new LocalSevenBuffExecutor(assets,executor);
        executor=new LocalCrystalContractExecutor(assets,executor);
        executor=new LocalCollectBoxExecutor(assets,services.GetRequiredService<ILocalCollectBoxes>(),executor);
        executor=new LocalTitleBookExecutor(assets,executor);
        executor=new LocalCrystalCycleExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalWeaponRentalExecutor(assets,services.GetRequiredService<LocalWeaponRentalCatalog>(),executor);
        executor=new LocalBuffRegistrationExecutor(assets,services.GetRequiredService<ILocalSkillCatalog>(),executor);
        executor=new LocalBattlePassExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().BattlePass,services.GetRequiredService<ILocalItemTemplates>(),executor,experienceItems:services.GetRequiredService<LocalCommerceCatalog>().BattlePassExperience,
            towns:services.GetRequiredService<ILocalTownRoutes>());
        executor=new LocalHpMpRecoveryExecutor(assets,executor);
        executor=new LocalPotionExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),executor,
            clientDelegatedCombatEnabled:delegatedCombat,towns:services.GetRequiredService<ILocalTownRoutes>(),quests:quests);
        executor=new LocalRidingPotionExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),executor);
        executor=new LocalRaidEffectCoinExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor,
            isClient110?services.GetRequiredService<LocalCommerceCatalog>().Client110Firecracker:null);
        executor=new LocalPetCareExecutor(assets,services.GetRequiredService<LocalCommerceCatalog>().PetCare,executor);
        executor=new LocalDisguiseExecutor(assets,services.GetRequiredService<LocalDisguiseCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalUniqueAvatarActionExecutor(assets,services.GetRequiredService<LocalUniqueAvatarActionCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=AccountItemExecutors(services,planningAssets,executor);
        executor=new LocalFatigueItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        if(assets is ILocalAradStore arad)
        {
            executor=new LocalAradRuntimeExecutor(arad,assets,services.GetRequiredService<ILocalAradRosterProvider>(),
                services.GetRequiredService<LocalAradRuntimeCatalog>(),services.GetRequiredService<LocalAradEconomyCatalog>(),
                services.GetRequiredService<LocalAradConquestCatalog>(),executor);
            executor=new LocalAradPresetExecutor(arad,executor);
        }
        if(assets is ILocalAdventurePurchaseStore adventurePurchases)
            executor=new LocalAdventurePurchaseExecutor(assets,adventurePurchases,new(services.GetRequiredService<LocalPvfItemTemplates>(),
                progression,services.GetRequiredService<ILocalSkillCatalog>()),executor);
        if(assets is ILocalClient110AccountFlagStore accountFlags)
            executor=new LocalClient110AccountFlagExecutor(assets,accountFlags,
                services.GetService<Client110AccountFlagCatalog>()??Client110AccountFlagCatalog.Default,executor);
        if(planningAssets==null)executor=new LocalAradConquestExecutor(services.GetRequiredService<LocalAradConquestService>(),executor);
        executor=new LocalExperienceItemExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),progression,
            services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalLevelTicketExecutor(assets,services.GetRequiredService<LocalPvfItemTemplates>(),(ILocalQuestTicketCatalog)quests,
            progression,services.GetRequiredService<ILocalSkillCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalPlayerMailExecutor(services.GetRequiredService<ILocalPlayerMailStore>(),services.GetRequiredService<ILocalPlayerMailPolicy>(),executor);
        executor=new LocalRevivalExecutor(assets,executor);
        if(delegatedCombat)executor=new LocalDungeonSettlementExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,executor,
            rental:planningAssets is null?services.GetRequiredService<LocalWeaponRentalCatalog>():null,
            cardRewards:services.GetRequiredService<ILocalDungeonCardRewardCatalog>(),
            paidCardRewards:services.GetRequiredService<ILocalDungeonPaidCardRewardCatalog>(),
            specialRewards:services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),oculus:services.GetRequiredService<ILocalOculusCatalog>(),
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>(),
            completionRewards:services.GetRequiredService<ILocalDungeonCompletionRewardCatalog>(),luck:luck,
            clearExperience:services.GetRequiredService<ILocalDungeonClearExperienceCatalog>(),progression:progression,
            skills:services.GetRequiredService<ILocalSkillCatalog>(),guildStore:guildStore,guildCatalog:services.GetRequiredService<ILocalGuildDungeonCatalog>(),
            guildGrowth:services.GetRequiredService<ILocalGuildGrowthCatalog>(),guildItems:services.GetRequiredService<ILocalItemTemplates>(),
            operationHopeRewards:services.GetRequiredService<ILocalOperationHopeRewardCatalog>(),
            advancedClearCards:services.GetService<IClient110AdvancedClearCardPlanner>(),
            guildClearExpBonus:(ch,now)=>ch.Gameplay.Guild is {Id:>0} g&&Client110GuildRuntimeBridge.GuildExtStore is {} ext
                &&ext.GetActiveDungeonExpBonusPercent(g.Id,ch.Id,now) is >0 and var pct?(byte?)pct:null);
        if(delegatedCombat)executor=new LocalTournamentExitExecutor(assets,new LocalTournamentExecutor(assets,services.GetRequiredService<ILocalItemTemplates>(),executor));
        if(delegatedCombat)executor=new LocalDungeonSpecialRewardCountExecutor(assets,services.GetRequiredService<ILocalDungeonSpecialRewardCatalog>(),executor,
            oculusRewards:services.GetRequiredService<ILocalOculusRewardCatalog>(),
            blackPurgatory:services.GetRequiredService<ILocalBlackPurgatoryCatalog>(),blackRewards:services.GetRequiredService<ILocalBlackExileRewardCatalog>(),
            unlimitedRaidChallenges:services.GetRequiredService<LocalEntryOptions>().UnlimitedRaidChallenges);
        if(delegatedCombat)executor=new LocalRubyTreasureExecutor(assets,services.GetRequiredService<ILocalDungeonCatalog>(),services.GetRequiredService<ILocalItemTemplates>(),
            services.GetRequiredService<ILocalTownRoutes>(),executor);
        executor=new LocalGmExecutor(assets,quests,services.GetRequiredService<LocalPvfItemTemplates>().GetGm,
            services.GetRequiredService<LocalGmPolicy>(),executor,services.GetRequiredService<LocalCommerceCatalog>().FindGmSpecialItem,
            services.GetRequiredService<LocalGmApcCatalog>().Get,delegatedCombat,
            weiyangMail:services.GetRequiredService<LocalGmWeiyangMailRules>(),
            progression:progression,skills:services.GetRequiredService<ILocalSkillCatalog>());
        executor=new LocalFateExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor);
        executor=new LocalFateBoxExecutor(assets,services.GetRequiredService<ILocalFateCatalog>(),executor,
            services.GetRequiredService<ILocalFateRewardBoxCatalog>());
        executor=new LocalFateExchangeExecutor(assets,services.GetRequiredService<ILocalFateExchangeCatalog>(),executor);
        executor=new LocalArcadeExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalArcadeCatalog>(),executor,delegatedCombat,services.GetRequiredService<ILocalQuestCatalog>());
        executor=new LocalOculusExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalOculusCatalog>(),executor,delegatedCombat,assetsStore:assets);
        if(raidLobbies)
        {
            executor=new LocalRaidExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<ILocalRaidLobbyCatalog>(),executor,assets,
                services.GetRequiredService<LocalRaidRecruiting>());
            executor=new LocalRaidDungeonExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,
                services.GetRequiredService<ILocalRaidLobbyCatalog>(),services.GetRequiredService<ILocalRaidStageCatalog>(),
                services.GetRequiredService<ILocalRaidDungeonCatalog>(),executor,sirocoForms:services.GetRequiredService<SirocoBossFormSourceBindings>());
            executor=new LocalRaidClockExecutor(services.GetRequiredService<ILocalEntryStore>(),
                services.GetRequiredService<ILocalRaidStageCatalog>(),executor,sirocoForms:services.GetRequiredService<SirocoBossFormSourceBindings>(),
                raidDungeons:services.GetRequiredService<ILocalRaidDungeonCatalog>());
            executor=new LocalRaidPreyReturnExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,
                services.GetRequiredService<ILocalRaidStageCatalog>(),services.GetRequiredService<ILocalRaidDungeonCatalog>(),
                executor,services.GetRequiredService<ILocalTownRoutes>(),
                sirocoForms:services.GetRequiredService<SirocoBossFormSourceBindings>());
        }
        if(delegatedCombat)executor=new LocalAbaddonMechanicsExecutor(assets,executor);
        executor=new LocalTutorialExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,services.GetRequiredService<ILocalTutorialCatalog>(),services.GetRequiredService<ILocalTownRoutes>(),executor);
        if(planningAssets is null)
        {
            if(delegatedCombat)executor=new LocalBlackPurgatoryDailyRewardExecutor(assets,
                services.GetRequiredService<ILocalBlackExileRewardCatalog>(),executor,
                unlimitedChallenges:services.GetRequiredService<LocalEntryOptions>().UnlimitedRaidChallenges);
            if(delegatedCombat)executor=new LocalRaidLobbyExecutor(services.GetRequiredService<ILocalEntryStore>(),
                services.GetRequiredService<LocalPartyWorld>(),services.GetRequiredService<ILocalTownRoutes>(),
                services.GetRequiredService<ILocalExileCatalog>(),services.GetRequiredService<ILocalBlackPurgatoryCatalog>(),executor);
            if(raidLobbies)executor=new LocalRaidSharedPlayerExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,
                services.GetRequiredService<LocalRaidRecruiting>(),executor,services.GetRequiredService<ILocalTownRoutes>(),
                services.GetRequiredService<ILocalRaidLobbyCatalog>(),progression);
            if(raidLobbies)executor=new LocalRaidRewardClaimExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,
                services.GetRequiredService<ILocalRaidRewardStore>(),executor,services.GetRequiredService<ILocalRaidSourceRewardCatalog>());
            if(raidLobbies)executor=new LocalRaidBiddingExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,
                services.GetRequiredService<ILocalRaidBiddingStore>(),services.GetRequiredService<LocalRaidRecruiting>(),
                services.GetRequiredService<LocalRaidBiddingCoordinator>(),executor);
            executor=new LocalPartyAdmissionExecutor(services.GetRequiredService<ILocalEntryStore>(),services.GetRequiredService<LocalPartyWorld>(),executor);
            executor=new LocalPartyDungeonGuardExecutor(executor);
        }
        executor=new LocalChatExecutor(services.GetRequiredService<ILocalEntryStore>(),assets,services.GetRequiredService<ILocalItemTemplates>(),executor);
        executor=new LocalGuildCargoExecutor(services.GetRequiredService<ILocalGuildCargoStore>(),assets,services.GetRequiredService<ILocalGuildCargoPolicy>(),executor);
        executor=new LocalGuildServicesExecutor(services.GetRequiredService<ILocalGuildServicesStore>(),executor);
        executor=new LocalGuildGrowthExecutor(services.GetRequiredService<ILocalGuildGrowthStore>(),assets,services.GetRequiredService<ILocalGuildGrowthCatalog>(),executor);
        executor=new LocalGuildExecutor(services.GetRequiredService<ILocalGuildPanelStore>(),assets,services.GetRequiredService<ILocalGuildCatalog>(),executor);
        if (planningAssets is null && assets is IClient110AchievementStore achievements
            && services.GetService<Client110AchievementSupport>()?.Catalog is not null)
            executor = new Client110AchievementExecutor(achievements, executor);
        if (planningAssets is null && assets is IClient110AdventureCollectionStore advCollectionStore
            && services.GetService<Client110AdventureCollectionSupport>()?.Catalog is not null)
            executor = new Client110AdventureCollectionExecutor(advCollectionStore, executor);
        if (planningAssets is null && assets is IClient110MonsterCollectionStore monsterCollectionStore
            && services.GetService<Client110MonsterCollectionSupport>()?.Catalog is not null)
            executor = new Client110MonsterCollectionExecutor(monsterCollectionStore, executor);
        if (planningAssets is null && assets is IClient110ItemDictionaryBookmarkStore bookmarkStore)
            executor = new Client110ItemDictionaryBookmarkExecutor(bookmarkStore, executor);
        if (planningAssets is null && assets is IClient110SkinStorageStore skinStorageStore)
            executor = new Client110SkinStorageExecutor(skinStorageStore, executor);
        if (planningAssets is null && assets is ILocalAradGabrielStore aradGabrielStore
            && services.GetService<LocalAradGabrielSupport>()?.Catalog is { Enabled: true })
            executor = new LocalAradGabrielExecutor(aradGabrielStore, executor);
        if (planningAssets is null && assets is IClient110ReturnStore returnStore
            && services.GetService<Client110ReturnSupport>()?.Catalog is { } returnCatalog)
            executor = new Client110ReturnExecutor(assets, returnStore, returnCatalog, executor);
        if (planningAssets is null && assets is IClient110MainMissionStore mainMissionStore
            && services.GetService<Client110MainMissionSupport>()?.Catalog is { } mainMission)
            executor = new Client110MainMissionExecutor(assets, mainMissionStore, mainMission, executor);
        if (planningAssets is null && assets is IClient110CardLotteryStore cardLotteryStore
            && services.GetService<Client110CardLotterySupport>()?.Catalog is { } cardLottery)
            executor = new Client110CardLotteryExecutor(assets, cardLotteryStore, cardLottery, executor);
        if (planningAssets is null && assets is IClient110AttendanceEventsStore attendanceEventsStore)
        {
            var attendanceCatalog = services.GetService<Client110AttendanceEventsSupport>()?.Catalog
                ?? Client110AttendanceEventCatalogData.Empty;
            var commerceConcrete = services.GetService<LocalCommerceCatalog>();
            executor = new Client110AttendanceEventsExecutor(
                assets,
                attendanceEventsStore,
                attendanceCatalog,
                commerceConcrete is null ? null : () => commerceConcrete.BattlePass,
                services.GetService<ILocalItemTemplates>(),
                executor,
                accountCargo: commerceConcrete is null ? null : () => commerceConcrete.AccountCargo);
        }
        if (planningAssets is null && assets is IClient110GrowthSupportStore growthSupportStore)
        {
            var growthSupportCatalog = services.GetService<Client110GrowthSupportSupport>()?.Catalog
                ?? Client110GrowthSupportCatalogData.Empty;
            executor = new Client110GrowthSupportExecutor(
                assets,
                growthSupportStore,
                growthSupportCatalog,
                services.GetService<ILocalItemTemplates>(),
                executor);
        }
        if (isClient110 && planningAssets is null && services.GetService<Client110FestivalCatalog>() is {} duskyCatalog)
            executor = new Client110DuskyEventExecutor(assets, services.GetRequiredService<ILocalItemTemplates>(),
                () => duskyCatalog.GetActiveEventIds().Contains(Client110DuskyEvent.Id), executor);
        if(planningAssets is null&&assets is IClient110DumplingMissionStore dumplingClaims
            &&assets is IClient110DumplingHouseStore dumplingHouse
            &&services.GetService<Client110DumplingMissionSupport>()?.Catalog is {} dumplingMissions)
            executor=new Client110DumplingMissionExecutor(assets,dumplingHouse,dumplingClaims,dumplingMissions,executor);
        if (planningAssets is null && assets is IClient110NightmareCloisterStore nightmareCloisterStore)
        {
            var nightmareCatalog = services.GetService<Client110NightmareCloisterSupport>()?.Catalog
                ?? Client110NightmareCloisterCatalogData.Empty;
            executor = new Client110NightmareCloisterExecutor(
                assets,
                nightmareCloisterStore,
                nightmareCatalog,
                services.GetService<ILocalItemTemplates>(),
                executor);
        }
        if (planningAssets is null && assets is IClient110ChnWeeklyMissionStore chnWeeklyMissionStore)
        {
            var chnWeeklyCatalog = services.GetService<Client110ChnWeeklyMissionSupport>()?.Catalog
                ?? Client110ChnWeeklyMissionCatalogData.Empty;
            executor = new Client110ChnWeeklyMissionExecutor(
                assets,
                chnWeeklyMissionStore,
                chnWeeklyCatalog,
                services.GetService<ILocalItemTemplates>(),
                executor);
        }
        if (planningAssets is null && services.GetService<Client110ExchangePaymentItemSupport>()?.Catalog is { } exchangePaymentItem)
            executor = new Client110ExchangePaymentItemExecutor(assets, exchangePaymentItem, executor);
        return new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor));
    }
}
