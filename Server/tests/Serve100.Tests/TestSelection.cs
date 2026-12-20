using System.Text.Json;

namespace Serve100.Tests;

internal sealed record TestCase(string Group,string Name,Func<Task> Run,bool Smoke=false)
{
    internal string Id=>Group+"::"+Name;
}

internal sealed class TestOptions
{
    internal const string Usage="Use --root <directory> [--suite basic|portable|full] [--group <module or test class>] [--case <name substring>] [--rerun-failed <report.json>] [--list] [--all] [--evidence-root <readonly directory>]";
    internal string Root="",Suite="basic";
    internal string? EvidenceRoot,FailedReport;
    internal bool SuiteSeen,List,All;
    internal List<string> Groups=[];
    internal List<string> Cases=[];
    internal bool HasFilters=>Groups.Count!=0||Cases.Count!=0||FailedReport!=null;
    internal bool DefaultSmoke=>!List&&!All&&!SuiteSeen&&!HasFilters;
    internal bool IsFiltered=>HasFilters||DefaultSmoke;

    internal static TestOptions Parse(string[] args)
    {
        var options=new TestOptions();bool rootSeen=false;
        for(int index=0;index<args.Length;index++)
        {
            string argument=args[index];
            if(argument is "--list" or "--all")
            {
                if(argument=="--list"){if(options.List)throw new ArgumentException("Duplicate --list");options.List=true;}
                else{if(options.All)throw new ArgumentException("Duplicate --all");options.All=true;}
                continue;
            }
            if(argument is not "--root" and not "--suite" and not "--group" and not "--case" and not "--rerun-failed" and not "--evidence-root"
                || index+1>=args.Length||args[index+1].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException(Usage);
            string value=args[++index];if(string.IsNullOrWhiteSpace(value))throw new ArgumentException("Empty value for "+argument);
            switch(argument)
            {
                case "--root":if(rootSeen)throw new ArgumentException("Duplicate --root");rootSeen=true;options.Root=value;break;
                case "--suite":if(options.SuiteSeen)throw new ArgumentException("Duplicate --suite");options.SuiteSeen=true;options.Suite=value;break;
                case "--group":
                    var groups=value.Split(',');if(groups.Any(string.IsNullOrWhiteSpace))throw new ArgumentException("Empty test group");
                    options.Groups.AddRange(groups.Select(group=>group.Trim()));break;
                case "--case":options.Cases.Add(value);break;
                case "--rerun-failed":if(options.FailedReport!=null)throw new ArgumentException("Duplicate --rerun-failed");options.FailedReport=value;break;
                case "--evidence-root":if(options.EvidenceRoot!=null)throw new ArgumentException("Duplicate --evidence-root");options.EvidenceRoot=value;break;
            }
        }
        if(!rootSeen||options.Suite is not "basic" and not "portable" and not "full")throw new ArgumentException(Usage);
        if(options.EvidenceRoot!=null&&options.Suite!="full")throw new ArgumentException("External original evidence is an explicit full-suite input");
        if(options.All&&options.HasFilters)throw new ArgumentException("--all cannot be combined with test filters");
        return options;
    }
}

internal static class TestSelection
{
    internal static readonly IReadOnlyDictionary<string,string[]> Aliases=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["raids-game"]=["LegacyAntonLukeRuntimeTests","LegacyFiendwarRuntimeTests","LocalRaidIdentifyProtocolTests","LocalRaidP2pProtocolTests","LocalRaidPersonalSceneTests","LocalRaidRecruitingTests","LocalRaidSharedPartyTests","LocalRaidSharedRuntimeTests","LocalRaidSharedSourceTests","RaidAdmissionTests","RaidClockOwnerTests","RaidClockTests","RaidInitializationFactoryTests","RaidInitializationRuntimeTests","RaidMechanicsTests","RaidOzmaDomainTests","RaidPartyProtocolTests","RaidPreyBattleClearTests","RaidPreyEntryOwnerTests","RaidPreyPrefixTests","RaidPreyReturnOwnerTests","RaidPreyRuntimeTests","RaidPreySourceTests","RaidPreySpawnTests","RaidProtocolTests","RaidRecruitProtocolTests","RaidRunWitnessTests","RaidSanityTests","RaidSharedSceneProtocolTests","RaidShipTests","RaidSirocoFinalParticipationTests","RaidSirocoFormTests","RaidSirocoOccupancyActivationTests","RaidSirocoOccupancyTests","RaidSirocoSharedHpCompositeTests","RaidSirocoSharedHpTests","RaidSirocoTerminalTests","RaidStageBattleClearTests","RaidStageProtocolTests","RaidStageReturnTests","RaidStageRuntimeTests","RaidVmSymbolTests"],
        ["test-tools"]=["BuildIdentity","TestSelectionTests"],
        ["protocol"]=["ProtocolTests","TownProtocolTests","DungeonDropProtocolTests"],
        ["framework"]=["ArchitectureTests","LifecycleTests","TcpTests","CounterTests","SharedBoundaryTests","LongTaskTests","PublicationTests","ConnectionQuotaTests"],
        ["entry"]=["LocalEntryTests","LocalEntryMySql","LocalChannelTests","InputPreflightTests","LocalEntryHostTests","ConfigurationTests"],
        ["LocalEntryTests"]=["LocalEntryMySql"],
        ["LocalCharacterRenameTests"]=["LocalCharacterRenameMySql"],
        ["LocalCharacterSlotTests"]=["LocalCharacterSlotMySql"],
        ["LocalGameplayRulesTests"]=["LocalGameplayRulesMySql"],
        ["LocalPremiumTests"]=["LocalPremiumMySql"],
        ["LocalSkillMasterTests"]=["LocalSkillMasterMySql"],
        ["LocalSkillStyleIntegrationTests"]=["LocalSkillStyleMySql"],
        ["LocalSkillStylePurchaseTests"]=["LocalSkillStylePurchaseMySql"],
        ["BattlePassTests"]=["BattlePassMySql"],
        ["InventoryExpansionTests"]=["InventoryExpansionMySql"],
        ["MySqlAssetConcurrencyTests"]=["MySqlAssetConcurrency"],
        ["AssetsTests"]=["AssetsMySql"],
        ["EquipmentAssetsTests"]=["EquipmentAssetsMySql"],
        ["AbsoluteAvatarTests"]=["AbsoluteAvatarMySql"],
        ["AvatarCompoundTests"]=["AvatarCompoundMySql"],
        ["UniqueAvatarTests"]=["UniqueAvatarMySql"],
        ["AvatarEmblemTests"]=["AvatarEmblemMySql"],
        ["EmblemCompoundTests"]=["EmblemCompoundMySql","EmblemCompoundActualMySql"],
        ["AvatarDisassemblyTests"]=["AvatarDisassemblyMySql"],
        ["AvatarAbilityChangeTests"]=["AvatarAbilityChangeMySql"],
        ["AvatarCloneMoveTests"]=["AvatarCloneMoveMySql"],
        ["AvatarDrillTests"]=["AvatarDrillMySql"],
        ["AvatarDyeTests"]=["AvatarDyeMySql"],
        ["PetCareTests"]=["PetCareMySql"],
        ["PetGrowthTests"]=["PetGrowthMySql"],
        ["PetRenameTests"]=["PetRenameMySql"],
        ["PetConsumableTests"]=["PetConsumableMySql"],
        ["AuraSkinTests"]=["AuraSkinMySql","AuraSkinActualPvfMySql"],
        ["AutomaticRepairTests"]=["AutomaticRepairMySql"],
        ["CargoStageGiftTests"]=["CargoStageGiftMySql"],
        ["ContainerCouponTests"]=["ContainerCouponMySql"],
        ["OculusEntryTests"]=["OculusEntryMySql"],
        ["OculusEntryLedgerTests"]=["OculusEntryLedgerMySql"],
        ["OculusGuideBindingTests"]=["OculusGuideBindingMySql"],
        ["OculusPartyTests"]=["OculusPartyMySql"],
        ["OculusLayoutTests"]=["OculusLayoutMySql"],
        ["OculusRepairTests"]=["OculusRepairMySql"],
        ["OculusRetreatTests"]=["OculusRetreatMySql"],
        ["OculusRitualTests"]=["OculusRitualMySql"],
        ["OculusRitualTcpTests"]=["OculusRitualTcpMySql"],
        ["OculusSceneRulesTests"]=["OculusSceneRulesMySql"],
        ["OculusSettlementTests"]=["OculusSettlementMySql"],
        ["LocalCrystalContractTests"]=["LocalCrystalContractMySql"],
        ["LocalCrystalContractHostTests"]=["LocalCrystalContractHostMySql"],
        ["BattlePassCombatProofTests"]=["BattlePassCombatProofMySql"],
        ["BattlePassSocialTests"]=["BattlePassSocialMySql"],
        ["LocalWeaponTests"]=["LocalWeaponMySql"],
        ["OculusBossDropTests"]=["OculusBossDropMySql"],
        ["OculusBossEquipmentTests"]=["OculusBossEquipmentMySql"],
        ["OculusCoinTests"]=["OculusCoinMySql"],
        ["OculusCommerceTests"]=["OculusCommerceMySql"],
        ["SharedMaterialStorageTests"]=["SharedMaterialStorageMySql"],
        ["TownTransitionTests"]=["TownTransitionMySql"],
        ["RevivalMigrationTests"]=["RevivalMySql"],
        ["BuiltInPotionTests"]=["BuiltInPotionMySql"],
        ["NativePercentPotionTests"]=["NativePercentPotionMySql"],
        ["NativeStatPotionTests"]=["NativeStatPotionMySql"],
        ["StatusRecoveryPotionTests"]=["StatusRecoveryPotionMySql"],
        ["HpMpRecoveryTests"]=["HpMpRecoveryMySql"],
        ["FatigueItemTests"]=["FatigueItemMySql","FatigueItemActualMySql"],
        ["FatigueItemProtocolTests"]=["FatigueItemProtocolMySql"],
        ["NativeApcPotionTests"]=["NativeApcPotionMySql"],
        ["SkillMaterialConsumptionTests"]=["SkillMaterialConsumptionMySql"],
        ["LocalQualityBoxTests"]=["LocalQualityBoxMySql"],
        ["LocalRandomBoxTests"]=["LocalRandomBoxMySql"],
        ["LocalLotteryTests"]=["LocalLotteryMySql"],
        ["client-tools"]=["ClientSourcePackageTests","InputPreflightTests"],
        ["town"]=["TownTransitionTests","TownTransitionMySql","TownProtocolTests","LocalTownResourceTests"],
        ["quests"]=["QuestDungeonCompletionTests","QuestDungeonCompletionMySql","QuestDungeonCompletionActualPvfMySql","QuestCallbackReplayTests","QuestCallbackReplayMySql","QuestCinematicTests","QuestCinematicMySql","QuestTicketTransactionMySql","MainlineQuestionTests","MainlineQuestionMySql","MainlineCinematicTests","MainlineCinematicMySql","MainlineCommunicatorTests","MainlineCommunicatorMySql","MainlineQuestDropTests","MainlineQuestDropMySql","LocalGameplayRulesTests","LocalGameplayRulesMySql"],
        ["QuestDungeonCompletionTests"]=["QuestDungeonCompletionMySql","QuestDungeonCompletionActualPvfMySql"],
        ["MainlineQuestDropTests"]=["MainlineQuestDropMySql"],
        ["QuestCinematicTests"]=["QuestCinematicMySql"],
        ["QuestTicketTransactionTests"]=["QuestTicketTransactionMySql"],
        ["DplQuestTicketTests"]=["DplQuestTicketMySql"],
        ["QuestTicketResourceTests"]=["QuestTicketResourceMySql"],
        ["MainlineCinematicTests"]=["MainlineCinematicMySql"],
        ["MainlineCommunicatorTests"]=["MainlineCommunicatorMySql"],
        ["QuestCallbackReplayTests"]=["QuestCallbackReplayMySql"],
        ["MainlineQuestionTests"]=["MainlineQuestionMySql"],
        ["dungeon"]=["GranForestTests","DungeonCombatTests","DungeonCombatMySql","LocalDungeonSettlementTests","LocalDungeonSettlementMySql","LocalDungeonSelectionReturnTests","DungeonDropProtocolTests","DungeonDropTests","DungeonDropMySql","DungeonDropResourceTests","DungeonDropIntegrationTests","DungeonDropIntegrationMySql","LocalDungeonCardRewardCatalogTests","DungeonPassiveCombatTests","DungeonPassiveCombatMySql","RevivalMigrationTests","Client110AdventureQuestMazeTests"],
        ["DungeonCombatTests"]=["DungeonCombatMySql"],
        ["DungeonPassiveCombatTests"]=["DungeonPassiveCombatMySql"],
        ["MainlineApcTests"]=["MainlineApcMySql"],
        ["DungeonDropTests"]=["DungeonDropMySql"],
        ["DungeonDropIntegrationTests"]=["DungeonDropIntegrationMySql"],
        ["assets"]=["AssetsTests","AssetsMySql","EquipmentAssetsTests","EquipmentAssetsMySql","GameplayAssetsTests","GameplayAssetsMySql","SharedMaterialStorageTests","SharedMaterialStorageMySql","SharedMaterialRulesTests","SharedMaterialSourcesTests","SharedMaterialResourceTests","EmblemResourceTests","EmblemPurchaseTests","AssetCarryingTests","AssetCarryingMySql","GoldExpansionTests","InventoryExpansionTests","InventoryExpansionMySql","RewardCarryingTests","LocalWeaponTests","LocalWeaponMySql","SpecialAssetsTests","SpecialAssetsIntegrationTests","SpecialAssetsIntegrationMySql"],
        ["commerce"]=["CommerceTests","CommerceIntegrationTests","CommerceIntegrationMySql","DungeonCommerceTests","WestCoastSaleTests","WestCoastSaleMySql","TownCommerceTests"],
        ["auction"]=["LocalAuctionTests","LocalAuctionMarketTests","LocalAuctionQuoteTests","LocalAuctionSequenceTests","LocalAuctionItemTests","LocalAuctionItemResourceTests","LocalAuctionItemQueryTests","LocalAuctionTransferBoundaryTests","LocalAuctionQueryTests","LocalAuctionProtocolTests","LocalAuctionResourceTests","LocalAuctionMySqlTests","LocalAuctionHostTests"],
        ["guild"]=["LocalGuildTests","LocalGuildCreationPacketTests","LocalGuildCreationHostTests","LocalGuildFoundingTests","LocalGuildFoundingMySqlTests","LocalGuildCreationMySqlTests","LocalGuildMembershipTests","LocalGuildMembershipMySqlTests","LocalGuildMembershipTcpTests","LocalGuildCargoTests","LocalGuildChatTests","LocalGuildServicesTests","LocalGuildGrowthTests","LocalGuildGrowthHostTests","LocalGuildGrowthMySqlTests","LocalGuildAuthenticationUpgradeTests","LocalGuildGrowthHostTcpTests","LocalGuildDungeonTests","LocalGuildDungeonRebaseTests","LocalGuildDungeonMySqlTests","LocalGuildPartyDungeonTests","GuardianGemAcquisitionTests"],
        ["potions"]=["PotionTests","PotionMySql"],
        ["repair"]=["EquipmentRepairTests","EquipmentRepairMySql"],
        ["mail"]=["PlayerMailTests","PlayerMailMySql","MailboxManagementTests"],
        ["LocalGmGameTests"]=["LocalGmCeraMySql","GmWebMySql","LocalGmGameMySql","LocalGmAcquisitionMySql"],
        ["OffhandWeaponTests"]=["OffhandWeaponMySql"],
        ["LocalCrystalPremiumTests"]=["LocalCrystalPremiumMySql"],
        ["LocalGmHostTests"]=["LocalGmHostMySql","LocalGmHostActualMySql"],
        ["LocalTeleportTests"]=["LocalTeleportMySql"],
        ["LocalAncientHeroLuckyBoxTests"]=["LocalAncientHeroLuckyBoxMySql"],
        ["AssetCarryingTests"]=["AssetCarryingMySql"],
        ["WestCoastSaleTests"]=["WestCoastSaleMySql"],
        ["AccountCargoGoldTests"]=["AccountCargoGoldMySql"],
        ["AvatarConversionTests"]=["AvatarConversionMySql"],
        ["CashAccountCargoTests"]=["CashAccountCargoMySql"],
        ["CashActionSourceTests"]=["CashActionSourceMySql"],
        ["CashAvatarCapacityTests"]=["CashAvatarCapacityMySql"],
        ["CashAvatarPeriodTests"]=["CashAvatarPeriodMySql"],
        ["CashAvatarTradeTests"]=["CashAvatarTradeMySql"],
        ["CashCargoTests"]=["CashCargoMySql"],
        ["CashCouponPurchaseTests"]=["CashCouponPurchaseMySql"],
        ["CashFatigueProtocolTests"]=["CashFatigueProtocolMySql"],
        ["CashFatiguePurchaseTests"]=["CashFatiguePurchaseMySql"],
        ["CashFreeWeeklyPurchaseTests"]=["CashFreeWeeklyPurchaseMySql"],
        ["CashGoldPurchaseTests"]=["CashGoldPurchaseMySql"],
        ["CashMonthlyPurchaseIntegrationTests"]=["CashMonthlyPurchaseIntegrationMySql"],
        ["CashNameTagIntegrationTests"]=["CashNameTagIntegrationMySql"],
        ["CashOrdinaryPurchaseTests"]=["CashOrdinaryPurchaseMySql"],
        ["CashOwlPurchaseTests"]=["CashOwlPurchaseMySql"],
        ["CashPetCapsulePurchaseTests"]=["CashPetCapsulePurchaseMySql"],
        ["CashWeeklyCalendarMigrationTests"]=["CashWeeklyCalendarMigrationMySql"],
        ["CommerceIntegrationTests"]=["CommerceIntegrationMySql"],
        ["EquipmentCraftTests"]=["EquipmentCraftMySql"],
        ["EquipmentRepairTests"]=["EquipmentRepairMySql"],
        ["ExperienceBookTests"]=["ExperienceBookMySql"],
        ["ExperienceItemProtocolTests"]=["ExperienceItemProtocolMySql"],
        ["InventoryDiscardTests"]=["InventoryDiscardMySql"],
        ["ItemQuickSlotsTests"]=["ItemQuickSlotsMySql"],
        ["LevelTicketTests"]=["LevelTicketMySql"],
        ["MonthlyGiftSourceTests"]=["MonthlyGiftSourceMySql"],
        ["NpcPurchaseTests"]=["NpcPurchaseMySql"],
        ["PotionTests"]=["PotionMySql"],
        ["SeriaExchangeTests"]=["SeriaExchangeMySql"],
        ["SpecialAssetsIntegrationTests"]=["SpecialAssetsIntegrationMySql"],
        ["CommonInventoryTests"]=["CommonInventoryMySql"],
        ["FateBoxTests"]=["FateBoxMySql"],
        ["FateIntroductionTests"]=["FateIntroductionMySql"],
        ["FateStorageTests"]=["FateStorageMySql"],
        ["FateExchangeStorageTests"]=["FateExchangeStorageMySql"],
        ["FateExchangeGameTests"]=["FateExchangeGameMySql"],
        ["FateExchangeTcpTests"]=["FateExchangeTcpMySql"],
        ["FateRewardBoxGameTests"]=["FateRewardBoxGameMySql"],
        ["FateRewardBoxTcpTests"]=["FateRewardBoxTcpMySql"],
        ["FateStoryCloseTests"]=["FateStoryCloseMySql"],
        ["FateRulesTests"]=["FateRulesMySql"],
        ["FateHostTests"]=["FateHostMySql"],
        ["LocalDungeonSettlementTests"]=["LocalDungeonSettlementMySql"],
        ["AbaddonTests"]=["AbaddonMySql"],
        ["RubyCurseTests"]=["RubyCurseMySql"],
        ["RubyExtensionTests"]=["RubyExtensionMySql"],
        ["StormLaneTests"]=["StormLaneMySql"],
        ["fate"]=["CommonInventoryTests","CommonInventoryMySql","FateBoxProtocolTests","FateBoxTests","FateBoxMySql","FateExchangeGameTests","FateExchangeGameMySql","FateExchangeProtocolTests",
            "FateExchangeResourceTests","FateExchangeStorageMySql","FateExchangeTcpTests","FateExchangeTcpMySql","FateHostMySql","FateIntroductionTests","FateIntroductionMySql",
            "FateProtocolTests","FateResourceTests","FateRewardBoxGameTests","FateRewardBoxGameMySql","FateRewardBoxResourceTests","FateRewardBoxTcpTests","FateRewardBoxTcpMySql",
            "FateRulesTests","FateRulesMySql","FateStorageTests","FateStorageMySql","FateStoryCloseTests","FateStoryCloseMySql","WeaponQualificationTests"],
        ["storage"]=["MySqlSchemaTests","MySqlSchemaLifecycleTests","MySqlHostStartupTests","CommitDiagnosticTests","SharedBoundaryTests","RevivalMigrationTests","MySqlLocalEntryIdentityTests","LocalCharacterRenameMySql","MySqlAssetConcurrency"],
        ["resources"]=["ResourceCacheTests","ResourceProfileTests","LocalTownResourceTests","DungeonDropResourceTests","InputPreflightTests"],
        ["logging"]=["DiagnosticsTests","ServerLoggingTests","DiagnosticHostFailureTests","BoundedLogRetentionTests","BoundedConsoleTests","CommitDiagnosticTests"],
        ["diagnostics"]=["DiagnosticLifecycleTests","DiagnosticsTests","ServerLoggingTests","DiagnosticHostFailureTests","BoundedLogRetentionTests","BoundedConsoleTests"],
        ["flow"]=["GameplayFullFlowMySql"],
        ["GameplayFullFlowTests"]=["GameplayFullFlowMySql"],
        ["bats"]=["BatTests","MySqlBatStartStop"],
        ["BatTests"]=["MySqlBatStartStop"],
        ["evidence"]=["EvidenceTests"]
    };

    internal static IReadOnlyList<TestCase> Select(IReadOnlyList<TestCase> catalog,TestOptions options)
    {
        if(catalog.Select(test=>test.Id).Distinct(StringComparer.Ordinal).Count()!=catalog.Count)
            throw new InvalidOperationException("Duplicate test identity in the registered catalog");
        var classNames=catalog.Select(test=>test.Group).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string group in options.Groups)
            if(!group.Equals("smoke",StringComparison.OrdinalIgnoreCase)&&!Aliases.ContainsKey(group)&&!classNames.Contains(group))
                throw new ArgumentException("Unknown test group or group unavailable in this suite: "+group);
        IEnumerable<TestCase> selected=catalog;
        if(options.DefaultSmoke)selected=selected.Where(test=>test.Smoke);
        if(options.Groups.Count!=0)selected=selected.Where(test=>options.Groups.Any(group=>MatchesGroup(test,group)));
        if(options.Cases.Count!=0)selected=selected.Where(test=>options.Cases.Any(name=>test.Name.Contains(name,StringComparison.OrdinalIgnoreCase)||test.Id.Contains(name,StringComparison.OrdinalIgnoreCase)));
        if(options.FailedReport!=null)
        {
            var failures=ReadFailures(options.FailedReport,catalog);
            selected=selected.Where(test=>failures.Contains(test.Id));
        }
        var result=selected.ToArray();
        if(result.Length==0)throw new ArgumentException("No tests match the selection; use --list to inspect available cases");
        return result;
    }

    private static bool MatchesGroup(TestCase test,string group)=>group.Equals("smoke",StringComparison.OrdinalIgnoreCase)?test.Smoke
        :test.Group.Equals(group,StringComparison.OrdinalIgnoreCase)||Aliases.TryGetValue(group,out var classes)&&classes.Contains(test.Group,StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ReadFailures(string path,IReadOnlyList<TestCase> catalog)
    {
        using var document=JsonDocument.Parse(File.ReadAllText(path));
        var result=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in document.RootElement.GetProperty("Results").EnumerateArray())
        {
            if(row.GetProperty("Passed").GetBoolean())continue;
            string? id=row.TryGetProperty("Id",out var identity)?identity.GetString():null;
            string? name=row.GetProperty("Name").GetString();
            var matches=catalog.Where(test=>id!=null?test.Id==id:test.Name==name).ToArray();
            if(matches.Length!=1)throw new ArgumentException("Failed case is missing or ambiguous in this suite: "+(id??name));
            result.Add(matches[0].Id);
        }
        if(result.Count==0)throw new ArgumentException("The supplied report has no failed cases");
        return result;
    }
}
