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

internal sealed class FoundationService(TcpServer server,IStateStore store,IResourceProvider resources,
    IHostApplicationLifetime lifetime,ILogger log,string probe,string stopFile,ICounterStore? counterStore,IAdjustmentStore? adjustmentStore,
    ILocalEntryStore? localStore,LocalCharacterTemplates? templates,string root,LocalTownRoutes? towns=null,
    ILocalDungeonCatalog? dungeons=null,LocalSkillCatalog? skills=null,LocalProgressionCatalog? progression=null,
    LocalQuestCatalog? quests=null,LocalCommerceCatalog? commerce=null,LocalPvfItemTemplates? items=null,RuntimeLogging? runtimeLog=null,
    LocalDungeonExperienceCatalog? dungeonExperience=null,LocalDungeonDropCatalog? dungeonDrops=null,
    LocalAwakeningMaterialDropCatalog? awakeningMaterials=null,
    LocalOculusBossEquipmentCatalog? oculusEquipment=null,
    LocalDungeonCardRewardCatalog? cardRewards=null,LocalDungeonPaidCardRewardCatalog? paidCardRewards=null,
    LocalGhentPremiumCardRewardCatalog? challengePaidCardRewards=null,
    LocalPlayerMailPolicy? mailPolicy=null,LocalCashAvatarCatalog? cashAvatars=null,
    LocalFateCatalog? fate=null,LocalFateExchangeCatalog? fateExchange=null,LocalFateRewardBoxCatalog? fateRewardBoxes=null,
    LocalArcadeCatalog? arcade=null,LocalEquipmentCraftCatalog? equipmentCraft=null,LocalGhentSpecialRewardCatalog? ghentSpecial=null,
    LocalOculusCatalog? oculus=null,LocalOculusRewardCatalog? oculusRewards=null,bool localGmCommands=false,
    LocalPvfRandomBoxCatalog? randomBoxes=null,LocalPvfAncientHeroLuckyBoxCatalog? ancientHeroLuckyBoxes=null,
    LocalDisguiseCatalog? disguises=null,LocalPvfCharacterRenameCatalog? characterRenames=null,
    LocalPvfContainerCouponCatalog? containerCoupons=null,LocalPvfCargoStageGiftCatalog? cargoStageGifts=null,
    LocalWisdomEquipmentCatalog? wisdomEquipment=null,LocalTutorialCatalog? tutorials=null,Guid? databaseId=null,
    string? pvfSha256=null,LocalMidsummer2021Catalog? midsummer2021=null,LocalMileageResources? mileageResources=null,
    LocalBackgroundResources? backgroundResources=null,LocalWatcherEquipmentCatalog? watcherEquipment=null,
    LocalWeiyangOddCatalog? weiyangOdd=null,LocalWeiyangAssetCatalog? weiyangAssets=null,
    LocalWeiyangRuntimeCatalog? weiyangRuntime=null,LocalWeiyangCompassBoxCatalog? weiyangBoxes=null,
    LocalWeiyangStaticChestCatalog? weiyangChests=null,LocalAuctionCatalog? auctions=null,ILocalGuildCatalog? guilds=null,
    ILocalGuildCargoPolicy? guildCargo=null,LocalExileCatalog? exile=null,
    LocalBlackPurgatoryCatalog? purgatory=null,LocalBlackExileRewardCatalog? blackExileRewards=null,
    LocalEvildomWarCatalog? evildomWar=null,LocalEvildomChallengeCatalog? evildomChallenge=null,
    LocalEvildomWarRewardCatalog? evildomRewards=null,Func<CancellationToken,Task>? raidRecovery=null,
    ILocalGuildGrowthCatalog? guildGrowth=null,ILocalGuildDungeonCatalog? guildDungeons=null,
    LocalOperationHopeRewardCatalog? operationHopeRewards=null,LocalRuneReconfigurationCatalog? runeReconfiguration=null,LocalRuneSynthesisCatalog? runeSynthesis=null,LocalWeaponRentalCatalog? rental=null,
    LocalWeiyangGroundRules? weiyangGround=null,LocalExpertJobCatalog? expertJobs=null,
    Client110SupplementalCatalog? client110Supplemental=null) : IHostedService
{
    private readonly CancellationTokenSource _watchStop=new();
    private Task _watch=Task.CompletedTask;
    private Task _postListenWarmup=Task.CompletedTask;
    private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _storageWatchFailure;

    internal static int ResolvePrewarmJobCount(IResourceProvider provider)
        => provider is PvfResourceProvider pvf ? pvf.BudgetPolicy.MaxJobId + 1 : 16;

    internal static bool TryRunLegacyCatalog(bool isClient110, ILogger logger, string catalogName, Action prepare)
    {
        if (!isClient110)
        {
            prepare();
            return true;
        }
        try
        {
            prepare();
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or InvalidOperationException)
        {
            logger.LogWarning("Client110LegacyCatalogSkipped Catalog={Catalog} Reason={Reason}", catalogName, ex.Message);
            return false;
        }
    }

    internal static T RunLegacyCatalog<T>(bool isClient110, ILogger logger, string catalogName, Func<T> prepare, T fallback)
    {
        if (!isClient110)
            return prepare();
        try
        {
            return prepare();
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or InvalidOperationException)
        {
            logger.LogWarning("Client110LegacyCatalogSkipped Catalog={Catalog} Reason={Reason}", catalogName, ex.Message);
            return fallback;
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        bool isClient110 = resources is PvfResourceProvider budgetPvf && budgetPvf.BudgetPolicy.IsClient110;
        var startupClock=System.Diagnostics.Stopwatch.StartNew();
        double previousPhase=0;
        long previousAllocation=GC.GetTotalAllocatedBytes();
        int previousGen0=GC.CollectionCount(0),previousGen1=GC.CollectionCount(1),previousGen2=GC.CollectionCount(2);
        void Phase(string name)
        {
            double total=startupClock.Elapsed.TotalMilliseconds;
            long allocated=GC.GetTotalAllocatedBytes();
            int gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2);
            log.LogInformation("StartupPhase Phase={Phase} Milliseconds={Milliseconds} TotalMilliseconds={TotalMilliseconds} AllocatedBytes={AllocatedBytes} Gen0={Gen0} Gen1={Gen1} Gen2={Gen2}",
                name,Math.Round(total-previousPhase,2),Math.Round(total,2),allocated-previousAllocation,gen0-previousGen0,gen1-previousGen1,gen2-previousGen2);
            previousPhase=total;previousAllocation=allocated;previousGen0=gen0;previousGen1=gen1;previousGen2=gen2;
        }
        if (store is MySqlStateStore mysqlStore)
            mysqlStore.AttachSlowDiagnostic(ev => log.LogWarning(
                "MySqlSlow Stage={Stage} ElapsedMs={ElapsedMs} Detail={Detail}",
                ev.Stage, ev.ElapsedMilliseconds, ev.Detail ?? ""));
        await store.InitializeAsync(cancellationToken);
        Phase("Storage");
        if(counterStore!=null)
        {await counterStore.InitializeCounterAsync(cancellationToken);log.LogInformation("TestCounterReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        if(adjustmentStore!=null)
        {await adjustmentStore.InitializeAdjustmentAsync(cancellationToken);log.LogInformation("TestSharedBoundaryReady Mode=TEST_ONLY FormalGameplay=PENDING");}
        ResourceProbe result=resources.Probe(probe);log.LogInformation("ResourceReady {Format} {Count} {Path} {Bytes} {Sha256}",result.Format,result.FileCount,result.Path,result.Bytes,result.Sha256);
        if(client110Supplemental is not null)
            log.LogInformation("Client110SupplementalCatalogReady HasIndependentDrops={HasIndependentDrops} IndependentDropPools={DropPools} HasEpicOptions={HasEpicOptions} EpicOptionLevels={OptionLevels} MaxOptionLevel={MaxOptionLevel}",
                client110Supplemental.HasIndependentDrops,client110Supplemental.IndependentDrops.Pools.Length,
                client110Supplemental.HasEpicOptions,client110Supplemental.EpicOptions.LevelCurve.Length,
                client110Supplemental.EpicOptions.MaxOptionLevel);
        Phase("ArchiveAndCacheOpen");
        if(LocalFixedExpirationPolicy.DisableFixedExpirations&&isClient110&&resources is PvfResourceProvider fixedExpiryPvf)
        {
            int fixedCount=LocalFixedExpirationCatalog.Prepare(fixedExpiryPvf);
            log.LogInformation("LocalFixedExpirationTemplatesReady Templates={Templates} ExtendedWireSeconds={ExtendedWireSeconds}",
                fixedCount,LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds);
            Phase("FixedExpirationIndex");
        }
        if(evildomChallenge is not null)
        {
            TryRunLegacyCatalog(isClient110,log,"EvildomChallenge",()=>
                log.LogInformation("LocalEvildomChallengePrepared Dungeons={Dungeons} NativeType=92 Channel=66 EntryPolicy={Policy} ClientUI=NOT_OBSERVED",
                    evildomChallenge.Prepare(),LocalEvildomChallengeEntryRules.Policy));
            Phase("EvildomChallenge");
        }
        if(evildomWar is not null)
        {
            TryRunLegacyCatalog(isClient110,log,"EvildomWar",()=>
                log.LogInformation("LocalEvildomWarPrepared Modes={Modes} EntryPolicy={Policy} ClientUI=NOT_OBSERVED",
                    evildomWar.Prepare(),LocalEvildomWarAdmissionRules.Policy));
            Phase("EvildomWar");
        }
        bool weiyangBoxesPrepared=false;
        Task? weiyangParallelTask=null;
        if(weiyangAssets is not null)
        {
            void PrepareWeiyang()
            {
                int creation=weiyangAssets.Prepare();weiyangRuntime?.Prepare();
                int boxes=0;
                if(weiyangBoxes is not null)
                    weiyangBoxesPrepared=TryRunLegacyCatalog(isClient110,log,"WeiyangCompassBoxes",()=>{boxes=weiyangBoxes.Prepare();});
                weiyangChests?.Prepare();
                weiyangGround?.PreparePartyCombat();
                if(localStore is MySqlStateStore weiyangStore&&weiyangOdd is not null)weiyangStore.BindWeiyangAttributes(weiyangOdd);
                log.LogInformation("LocalWeiyangReady CreationTemplates={Templates} StaticRuntimePrepared={RuntimePrepared} FirstCompassBoxes={Boxes} Policy={Policy} ClientUI=NOT_OBSERVED",
                    creation,weiyangRuntime is not null,boxes,LocalWeiyangSampling.Policy);
            }
            if(isClient110&&localStore!=null)
                weiyangParallelTask=Task.Run(PrepareWeiyang,cancellationToken);
            else
                PrepareWeiyang();
            Phase("Weiyang");
        }
        tutorials?.Prepare();
        Phase("Tutorial");
        Action? postListenWarmupWork=null;
        if(localStore!=null)
        {
            ArgumentNullException.ThrowIfNull(commerce);
            // Commerce 与 MySQL 已有道具查询只依赖只读 PVF / 数据库，提前与基础目录同步并行起跑。
            var commerceTask=Task.Run(()=>
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                int prepared=commerce.Prepare();
                int annualQuotes=RunLegacyCatalog(isClient110,log,"Annual2021FestivalBonuses",()=>commerce.Prepare2021FestivalBonuses(),0);
                log.LogInformation("Annual2021PurchaseBonusesReady Quotes={Quotes} ClientUI=NOT_OBSERVED",annualQuotes);
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "Commerce",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                return prepared;
            },cancellationToken);
            var existingIdsTask=localStore is MySqlStateStore mysqlForIds
                ?Task.Run(async ()=>(await mysqlForIds.ReadOwnedItemTemplateIdsAsync(cancellationToken)).ToArray(),cancellationToken)
                :Task.FromResult(Array.Empty<uint>());
            var expertJobsTask=expertJobs is null?Task.CompletedTask:Task.Run(()=>
            {
                expertJobs.Prepare();
                expertJobs.PrepareExtraction();
                expertJobs.PrepareTemplates();
            },cancellationToken);
            var templateTask=Task.Run(()=>templates!.Prepare(),cancellationToken);
            var townTask=Task.Run(()=>towns!.Prepare(),cancellationToken);
            var questTask=Task.Run(()=>quests!.Prepare(),cancellationToken);
            var arcadeTask=Task.Run(()=>arcade is null?0:RunLegacyCatalog(isClient110,log,"Arcade",()=>arcade.Prepare(),0),cancellationToken);
            await Task.WhenAll(localStore.InitializeLocalEntryAsync(cancellationToken),expertJobsTask);
            Phase("LocalEntryStorage");
            await Task.WhenAll(templateTask,townTask,questTask,arcadeTask);
            int count=templateTask.Result;
            int townCount=townTask.Result;
            int questCount=questTask.Result;
            int arcadeCount=arcadeTask.Result;
            bool rentalPrepared=false;
            if(rental is not null)
            {
                rentalPrepared=TryRunLegacyCatalog(isClient110,log,"WeaponRental",()=>
                {
                    log.LogInformation("LocalWeaponRentalPrepared Offers={Offers}",rental.Prepare());
                    items!.RegisterGiftTemplates(rental.PreparedTemplates.Where(t=>items.Get(t.TemplateId) is null));
                });
            }
            log.LogInformation("LocalArcadeReady Definitions={Count} CombatSource=ClientDelegated Economy=RewardFree ClientUI=NOT_OBSERVED",arcadeCount);
            Phase("CharactersTownsQuestsArcade");
            // 110CN 下将纯 100 级遗留副目录（黑鸦/流放者/洞察/旧翻牌/根特等）延后至开服监听后后台并行预热，
            // 开服前只完成选角、进城镇、商店、背包、打造的刚需路径及基础掉落目录。
            (int Dungeon,int Fate,int Exchange,int Boxes,bool OculusEquipmentReady,Action? DeferredDungeonDropsWork) PrepareWorld()
            {
                var worldClock=System.Diagnostics.Stopwatch.StartNew();double previousWorldPhase=0;
                void WorldPhase(string name)
                {
                    double total=worldClock.Elapsed.TotalMilliseconds;
                    log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                        name,Math.Round(total-previousWorldPhase,2));previousWorldPhase=total;
                }
                if(wisdomEquipment is not null)
                    TryRunLegacyCatalog(isClient110,log,"WisdomEquipment",()=>
                        log.LogInformation("LocalWisdomEquipmentPrepared Templates={Templates} Policy={Policy} NativeTriggerRates=UNCONFIRMED ClientUI=NOT_OBSERVED",
                            wisdomEquipment.Prepare(),LocalWisdomRules.BoostedPolicy));
                WorldPhase("WisdomEquipment");
                if(!isClient110)
                {
                    if(oculus is not null)
                    {
                        log.LogInformation("LocalOculusResourcesPrepared Modes={Modes} EntryFatigue=SemiRaidResource Lifecycle=PENDING ClientUI=NOT_OBSERVED",oculus.Prepare());
                        if(oculusRewards is not null)
                            log.LogInformation("LocalOculusRewardResourcesPrepared Templates={Templates} Period=RAW Consumption=PENDING ClientUI=NOT_OBSERVED",oculusRewards.Prepare(oculus.Modes));
                    }
                    WorldPhase("Oculus");
                    if(operationHopeRewards is not null)
                        TryRunLegacyCatalog(isClient110,log,"OperationHopeRewards",()=>
                            log.LogInformation("OperationHopeRewardsPrepared Templates={Templates}",operationHopeRewards.Prepare()));
                    if(watcherEquipment is not null)
                        TryRunLegacyCatalog(isClient110,log,"WatcherEquipment",()=>
                            log.LogInformation("LocalWatcherEquipmentPrepared Templates={Templates} Policy={Policy} NativeTriggerRates=UNCONFIRMED ClientUI=NOT_OBSERVED",
                                watcherEquipment.Prepare(),LocalWatcherRules.Policy));
                    WorldPhase("WatcherEquipment");
                }
                int dungeonCount=dungeons is LocalDungeonCatalog preparedCatalog
                    ?preparedCatalog.PreparedDefinitions().Length:dungeons!.Available(2,byte.MaxValue).Length;
                if(dungeons is LocalDungeonCatalog coverage)
                {
                    foreach(var skipped in coverage.QuestOnlyMainlineMazes)
                        log.LogInformation("LocalMainlineQuestOnlyMazeSkipped Dungeon={Dungeon} Maze={Maze} DeclarationHash={DeclarationHash} SelectorQuests={SelectorQuests}",
                            skipped.Dungeon,skipped.Maze,skipped.DeclarationHash,string.Join(',',skipped.SelectorQuests));
                    foreach(var issue in coverage.UnavailableMainlineMazes)
                        log.LogWarning("LocalMainlineMazeUnavailable Dungeon={Dungeon} Maze={Maze} Reason={Reason}",issue.Dungeon,issue.Maze,issue.Reason);
                }
                WorldPhase("DungeonDefinitions");
                int fateLayouts=0,fateExchangeCount=0,fateRewardBoxCount=0;
                if(!isClient110)
                {
                    if(exile is not null&&purgatory is not null&&blackExileRewards is not null&&dungeons is LocalDungeonCatalog raidDungeons)
                    {
                        exile.Prepare();purgatory.Prepare();
                        var rewardDefinitions=exile.Modes.Select(mode=>mode.FinalDungeon.Dungeon)
                            .Concat(purgatory.Modes.SelectMany(mode=>mode.Mazes).Select(maze=>maze.Dungeon))
                            .Concat(raidDungeons.BlackPurgatoryDailyDefinitions()).ToArray();
                        log.LogInformation("LocalBlackExilePrepared ExileModes={ExileModes} PurgatoryModes={PurgatoryModes} RewardTemplates={Templates} ClientUI=NOT_OBSERVED",
                            exile.Modes.Length,purgatory.Modes.Length,blackExileRewards.Prepare(rewardDefinitions));
                        WorldPhase("BlackExile");
                    }
                }
                // A stock 110 archive has no entrance. A registered event must load the complete reward chain before listening.
                fateLayouts=fate?.Prepare()??0;
                fateExchangeCount=fateExchange?.Prepare(fate?.Definition)??0;
                fateRewardBoxCount=fateRewardBoxes?.Prepare(fateExchange?.Definition)??0;
                if(isClient110 && fate?.Definition is not null && (fateExchangeCount==0 || fateRewardBoxCount==0))
                    throw new InvalidDataException("Incomplete Destiny II exchange or reward catalog");
                WorldPhase("Fate");
                dungeonExperience?.Prepare();
                WorldPhase("DungeonExperience");
                bool oculusEquipmentReady=false;
                Action? deferredDungeonDropsWork=null;
                TaskCompletionSource? deferredDungeonDropsTcs=null;
                if(dungeonDrops is not null)
                {
                    if(dungeons is not LocalDungeonCatalog preparedDungeons)
                        throw new InvalidOperationException("Ground rewards require the prepared native dungeon definitions");
                    if(isClient110)
                    {
                        var dropDefs=preparedDungeons.PreparedDefinitions().Concat(weiyangChests?.PreparedStaticChestDefinitions??[]).ToArray();
                        deferredDungeonDropsTcs=new(TaskCreationOptions.RunContinuationsAsynchronously);
                        dungeonDrops.AttachBackgroundPreparation(deferredDungeonDropsTcs.Task);
                        var capturedTcs=deferredDungeonDropsTcs;
                        deferredDungeonDropsWork=()=>
                        {
                            try
                            {
                                var dropClock=System.Diagnostics.Stopwatch.StartNew();
                                int pool=dungeonDrops.Prepare(dropDefs,_watchStop.Token);
                                log.LogInformation("LocalDungeonDropsReady Policy={Policy} Candidates={Candidates} Unsupported={Unsupported} IndependentRecords={IndependentRecords} IndependentSupported={IndependentSupported} FarmingBossTemplates={FarmingBossTemplates} PvfRewardDungeons={PvfRewardDungeons} PvfRewardGroups={PvfRewardGroups} PvfCompletionDungeons={PvfCompletionDungeons} PvfCompletionGroups={PvfCompletionGroups} IndependentCardEntries={IndependentCardEntries} Hash={Hash} DeferredMilliseconds={DeferredMs} DropParameters=PVFServerParameter WeightModel=sum-positive-pvf-weights;without-replacement CompletionSource=PVF-secretshop-dungeon-npc-and-difficulty-pools ClientUI=NOT_OBSERVED",
                                    LocalDungeonDropCatalog.Policy,pool,dungeonDrops.UnsupportedCount,dungeonDrops.IndependentDropRecordCount,dungeonDrops.IndependentDropSupportedRecordCount,dungeonDrops.FarmingBossTemplateCount,dungeonDrops.PvfRewardDungeonCount,dungeonDrops.PvfRewardGroupCount,dungeonDrops.PvfCompletionDungeonCount,dungeonDrops.PvfCompletionGroupCount,dungeonDrops.IndependentCardEntryCount,dungeonDrops.Hash,Math.Round(dropClock.Elapsed.TotalMilliseconds,2));
                                capturedTcs.TrySetResult();
                            }
                            catch(OperationCanceledException) when(_watchStop.IsCancellationRequested){capturedTcs.TrySetCanceled();}
                            catch(Exception dropEx){capturedTcs.TrySetException(dropEx);throw;}
                        };
                        WorldPhase("DungeonDropsDeferred");
                    }
                    else
                    {
                    int pool=dungeonDrops.Prepare(preparedDungeons.PreparedDefinitions().Concat(weiyangChests?.PreparedStaticChestDefinitions??[]),cancellationToken);
                    log.LogInformation("LocalDungeonDropsReady Policy={Policy} Candidates={Candidates} Unsupported={Unsupported} IndependentRecords={IndependentRecords} IndependentSupported={IndependentSupported} FarmingBossTemplates={FarmingBossTemplates} PvfRewardDungeons={PvfRewardDungeons} PvfRewardGroups={PvfRewardGroups} PvfCompletionDungeons={PvfCompletionDungeons} PvfCompletionGroups={PvfCompletionGroups} IndependentCardEntries={IndependentCardEntries} Hash={Hash} DropParameters=PVFServerParameter WeightModel=sum-positive-pvf-weights;without-replacement CompletionSource=PVF-secretshop-dungeon-npc-and-difficulty-pools ClientUI=NOT_OBSERVED",
                        LocalDungeonDropCatalog.Policy,pool,dungeonDrops.UnsupportedCount,dungeonDrops.IndependentDropRecordCount,dungeonDrops.IndependentDropSupportedRecordCount,dungeonDrops.FarmingBossTemplateCount,dungeonDrops.PvfRewardDungeonCount,dungeonDrops.PvfRewardGroupCount,dungeonDrops.PvfCompletionDungeonCount,dungeonDrops.PvfCompletionGroupCount,dungeonDrops.IndependentCardEntryCount,dungeonDrops.Hash);
                    WorldPhase("DungeonDrops");
                    if(awakeningMaterials is not null)
                    {
                        TryRunLegacyCatalog(isClient110,log,"AwakeningMaterials",()=>
                        {
                            awakeningMaterials.Prepare(preparedDungeons.PreparedDefinitions()
                                .Concat(exile?.Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon)??[]),oculus?.Modes,purgatory?.Modes);
                            log.LogInformation("LocalAwakeningMaterialDropsReady Policy={Policy} Hash={Hash} Items={Items} Source=etc/worlddrop.etc+etc/independent_drop.etc ClientUI=NOT_OBSERVED",
                                LocalAwakeningMaterialDropRules.Policy,awakeningMaterials.Hash,awakeningMaterials.PreparedItemCount);
                        });
                    }
                    WorldPhase("AwakeningMaterials");
                    if(oculusEquipment is not null)
                        oculusEquipmentReady=TryRunLegacyCatalog(isClient110,log,"OculusEquipment",()=>
                            log.LogInformation("LocalOculusBossEquipmentReady Candidates={Candidates} Policy={Policy} EpicRate={EpicRate}/{Denominator} MythicRate={MythicRate}/{Denominator} Source=PVF-Wisdom-pools-with-explicit-fallback-rates ClientUI=NOT_OBSERVED",
                                oculusEquipment.Prepare(),LocalOculusBossEquipmentRules.Policy,LocalOculusBossEquipmentRules.ReferenceEpic,
                                LocalOculusBossEquipmentRules.Denominator,LocalOculusBossEquipmentRules.ReferenceMythic,LocalOculusBossEquipmentRules.Denominator));
                    WorldPhase("OculusEquipment");
                    if(cardRewards is not null)
                        TryRunLegacyCatalog(isClient110,log,"FreeCardRewards",()=>
                            log.LogInformation("LocalFreeCardRewardsReady Levels={Levels} Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                                cardRewards.Prepare(cancellationToken),cardRewards.EquipmentCandidateCount,cardRewards.UnsupportedEquipmentCount,LocalDungeonCardRewardCatalog.Policy,cardRewards.Hash));
                    WorldPhase("FreeCardRewards");
                    if(paidCardRewards is not null)
                        TryRunLegacyCatalog(isClient110,log,"PaidCardRewards",()=>
                            log.LogInformation("LocalPaidCardRewardsReady Candidates={Candidates} Unsupported={Unsupported} Policy={Policy} Hash={Hash} Source=itemdropinfo_clearreward.etc ClientUI=NOT_OBSERVED",
                                paidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),paidCardRewards.PoolCount,LocalDungeonPaidCardRewardCatalog.Policy,paidCardRewards.Hash));
                    WorldPhase("PaidCardRewards");
                    if(challengePaidCardRewards is not null)
                        TryRunLegacyCatalog(isClient110,log,"ChallengePaidCardRewards",()=>
                            log.LogInformation("LocalChallengePaidCardRewardsReady Templates={Templates} Policy={Policy} Source=dungeonspecialreward.etc;section=dungeon premium card reward challenge;stageRows=1,2 ClientUI=NOT_OBSERVED",
                                challengePaidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()),LocalGhentPremiumCardRewardCatalog.ChallengePolicyPrefix));
                    WorldPhase("ChallengeCardRewards");
                    }
                }
                return (dungeonCount,fateLayouts,fateExchangeCount,fateRewardBoxCount,oculusEquipmentReady,deferredDungeonDropsWork);
            }
            var worldTask=Task.Run(PrepareWorld,cancellationToken);
            var characterResourcesTask=Task.Run(()=>
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                int maxJobCount=ResolvePrewarmJobCount(resources);
                byte[] jobs=Enumerable.Range(0,maxJobCount).Select(i=>(byte)i).Where(job=>templates!.Get(job) is not null).ToArray();
                int prepared=skills!.Prepare(jobs);progression!.Prepare(jobs);
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "SkillsAndProgression",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                timer.Restart();
                // These catalogs own their data; item registration stays on the
                // original serial path after all resource jobs have joined.
                if(characterRenames is not null)TryRunLegacyCatalog(isClient110,log,"CharacterRenames",characterRenames.Prepare);
                if(disguises is not null)TryRunLegacyCatalog(isClient110,log,"Disguises",disguises.Prepare);
                if(containerCoupons is not null)TryRunLegacyCatalog(isClient110,log,"ContainerCoupons",containerCoupons.Prepare);
                if(cargoStageGifts is not null)TryRunLegacyCatalog(isClient110,log,"CargoStageGifts",cargoStageGifts.Prepare);
                bool cashAvatarsReady=cashAvatars is not null&&TryRunLegacyCatalog(isClient110,log,"CashAvatars",()=>_=cashAvatars.Prepare());
                log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=WorldAndCommerce",
                    "SpecialItemsAndCashAvatars",Math.Round(timer.Elapsed.TotalMilliseconds,2));
                return (SkillCount:prepared,CashAvatarsReady:cashAvatarsReady);
            },cancellationToken);
            await Task.WhenAll(worldTask,commerceTask,characterResourcesTask,existingIdsTask,weiyangParallelTask??Task.CompletedTask);
            var (dungeonCount,fateLayouts,fateExchangeCount,fateRewardBoxCount,oculusEquipmentReady,deferredDungeonDropsWork)=worldTask.Result;
            int commerceCount=commerceTask.Result;
            uint[] existingIds=existingIdsTask.Result;
            Phase("WorldAndCommerceJoin");
            var (skillCount,cashAvatarsReady)=characterResourcesTask.Result;
            // Commerce completed with the independent world preparation above.
            items!.RegisterGiftTemplates(commerce.NpcPurchaseTemplates);
            if(expertJobs is not null)items.RegisterGiftTemplates(expertJobs.PreparedTemplates);
            if(weiyangAssets is not null)items.RegisterGiftTemplates(weiyangAssets.RequiredOrdinaryTemplates);
            if(weiyangBoxesPrepared)items.RegisterGiftTemplates(LocalWeiyangCompassBoxCatalog.TemplateIds.Select(id=>weiyangBoxes!.GetBox(id)!.Gift.Template));
            log.LogInformation("LocalNpcPurchasesReady Templates={Templates} UnsupportedProducts={Unsupported} ClientUI=NOT_OBSERVED",
                commerce.NpcPurchaseTemplates.Length,commerce.ProductGaps.Length);
            foreach(var gap in commerce.ProductGaps)
                log.LogDebug("LocalNpcProductGap Npc={Npc} Shop={Shop} Item={Item} Path={Path} Reason={Reason}",gap.Npc,gap.Shop,gap.Item,gap.Path,gap.Reason);
            Phase("Commerce");
            if(characterRenames is not null)items!.RegisterGiftTemplates(characterRenames.Templates);
            items!.RegisterGiftTemplates(commerce.BattlePassRewardTemplates);
            if(containerCoupons is not null)items.RegisterGiftTemplates(containerCoupons.Templates);
            if(cargoStageGifts?.Source is {} cargoStageSource)items.RegisterGiftTemplates([cargoStageSource]);
            if(randomBoxes is not null)
            {
                if(TryRunLegacyCatalog(isClient110,log,"RandomBoxes",()=>_=randomBoxes.Prepare(new uint[]{490708133}.Concat(commerce.TemplateIds).Concat(existingIds))))
                    items!.RegisterGiftTemplates(randomBoxes.Templates);
            }
            if(ancientHeroLuckyBoxes is not null)
            {
                TryRunLegacyCatalog(isClient110,log,"AncientHeroLuckyBoxes",()=>
                {
                    IEnumerable<uint> luckyRoots=isClient110
                        ?new uint[]{490708135u,490711263u,490712403u}
                        :new uint[]{490708135u};
                    if(randomBoxes is not null)luckyRoots=luckyRoots.Concat(randomBoxes.Templates.Select(t=>t.TemplateId));
                    int luckyBoxCount=ancientHeroLuckyBoxes.Prepare(luckyRoots.Concat(commerce.TemplateIds).Concat(existingIds));
                    items!.RegisterGiftTemplates(ancientHeroLuckyBoxes.Templates);
                    foreach(var unavailable in ancientHeroLuckyBoxes.Unavailable)
                        log.LogWarning("LocalAncientHeroLuckyBoxUnavailable Template={Template} Reason={Reason}",unavailable.Key,unavailable.Value);
                    log.LogInformation("LocalAncientHeroLuckyBoxReady Sources={Sources} Open=1829 Finish=1830 Gauge=1987 ClientUI=NOT_OBSERVED",luckyBoxCount);
                });
            }
            Phase("SpecialItemsAndCashAvatars");
            LocalMidsummer2021Definition? summerDefinition=null;
            uint[] summerRoots=[];
            uint[] guildRewardItems=[];
            LocalAdventureEconomyCatalog? adventureEconomy=null;
            // 110CN 下 Midsummer2021 解析 2024 新春「测神界天气 赢晴空好礼」(eventpurchasepackage.evt)，必须开服前就绪。
            TryRunLegacyCatalog(isClient110,log,"Midsummer2021",()=>
            {
                var summerCatalog=midsummer2021??throw new InvalidOperationException("Annual summer resources were not registered");
                summerCatalog.Prepare(items);
                var definition=summerCatalog.Get();
                summerDefinition=definition;
                summerRoots=definition.Rewards.Select(reward=>reward.Template.TemplateId)
                    .Append(definition.Ticket.TemplateId)
                    .Append(definition.CompleteReward.TemplateId)
                    .Concat(definition.CompleteRewards.Select(r=>r.Template.TemplateId))
                    .Distinct().ToArray();
            });
            if(!isClient110)
            {
                if(evildomRewards is not null)
                    TryRunLegacyCatalog(isClient110,log,"EvildomWarRewards",()=>
                        log.LogInformation("LocalEvildomWarRewardsPrepared Modes={Modes} Policy={Policy} ClientUI=NOT_OBSERVED",
                            evildomRewards.Prepare(),LocalEvildomWarRewardRules.Policy));
                guildRewardItems=guildDungeons is null?[]:RunLegacyCatalog<uint[]>(isClient110,log,"GuildDungeonResources",()=>
                {
                    if(!guildDungeons.PrepareConquestAvailability())
                    {
                        log.LogWarning("LocalGuildConquestUnavailable Reason={Reason}",LocalGuildDungeonRules.UnavailableConquest);
                        return [];
                    }
                    return guildDungeons.Resources.Dungeons.SelectMany(d=>d.Rewards).Select(r=>r.Item)
                        .Append(guildDungeons.Resources.RepeatRewardItem).Where(id=>id!=0).Distinct().ToArray();
                },[]);
                adventureEconomy=resources is PvfResourceProvider adventurePvf
                    ?RunLegacyCatalog<LocalAdventureEconomyCatalog?>(isClient110,log,"AdventureEconomy",()=>LocalAdventureEconomyResources.Read(adventurePvf),null)
                    :null;
            }
            var adventureProducts=adventureEconomy?.Offers.Values.Select(offer=>offer.ItemId)??Enumerable.Empty<uint>();
            var staticGiftRoots=quests!.RewardTemplateIds.Concat(commerce.TemplateIds).Concat(dungeons?.RubyResources?.TreasureIds??[])
                .Concat(summerRoots).Concat(guildRewardItems).Concat(adventureProducts).Concat(commerce.BattlePassRewardTemplates.Select(t=>t.TemplateId))
                .Distinct().ToArray();
            int giftBoxes;
            if(isClient110)
            {
                // 110CN 下开服前只登记契约全表(1ms 命中缓存)、玩家已有道具及 2024 测神界天气奖池礼盒（固定静态根集防缓存穿透）；
                // 全量 5 万静态礼盒延后到开服后后台预热，玩家开服瞬间打开任意未预热礼盒由 EnsureGiftBox 按需毫秒级解析。
                giftBoxes=commerce.PrepareGiftBoxes(existingIds,items);
                TryRunLegacyCatalog(true,log,"Client110DuskyIslandFirecracker",()=>commerce.PrepareClient110Firecracker(items!));
                if(summerRoots.Length>0)giftBoxes=commerce.PrepareGiftBoxes(summerRoots,items);
            }
            else
            {
                giftBoxes=commerce.PrepareGiftBoxes(staticGiftRoots,items);
                if(existingIds.Length>0)giftBoxes=commerce.PrepareGiftBoxes(existingIds,items);
            }
            if(cashAvatarsReady&&summerRoots.Length>0)
                TryRunLegacyCatalog(isClient110,log,"CashAvatarSummerGiftBoxes",()=>_=cashAvatars!.PrepareGiftBoxes(summerRoots));
            else if(cashAvatarsReady&&!isClient110)
                cashAvatars!.PrepareGiftBoxes(summerRoots);
            if(summerDefinition is {} readySummer)
                log.LogInformation("LocalMidsummer2021Ready Rewards={Rewards} CompleteReward={CompleteReward} ClientUI=NOT_OBSERVED",
                    readySummer.Rewards.Length,readySummer.CompleteReward.TemplateId);
            // 契约道具登记结果只写结构化日志：开礼包时靠登记表把契约折算成账号特权，
            // 登记不全就会留在背包里；不在运行目录落盘额外文件（PR #152 评审意见）。
            try
            {
                var contracts=LocalContractRegistry.Snapshot();
                log.LogInformation("LocalContractsReady Contracts={Contracts} Types={Types} ClientUI=NOT_OBSERVED",
                    contracts.Length,string.Join(',',contracts.Select(c=>c.PremiumType).Distinct().OrderBy(t=>t)));
            }
            catch(Exception contractError){log.LogWarning(contractError,"LocalContractsProbeFailed");}
            Phase("GiftBoxesAndContracts");
            // 宠物喂养/成长 110CN 下仅读 2 个小文件 (<10ms)，留在开服前保证首登宠物可用。
            commerce.PetCare.Prepare();
            commerce.PetGrowth.Prepare();
            var staticAvatarBoxRoots=quests.RewardTemplateIds.Concat(commerce.TemplateIds).ToArray();
            var staticDyeAndAbilityRoots=(cashAvatars?.TemplateIds??[]).Concat(commerce.GiftTemplateIds).Concat(commerce.TemplateIds).ToArray();
            void PrepareExtendedGiftDependencies()
            {
                if(runeSynthesis is not null)
                {
                    if(TryRunLegacyCatalog(isClient110,log,"RuneSynthesis",runeSynthesis.Prepare))
                        items!.RegisterGiftTemplates(runeSynthesis.TicketTemplates);
                }
                if(runeReconfiguration is not null)
                {
                    if(TryRunLegacyCatalog(isClient110,log,"RuneReconfiguration",()=>_=runeReconfiguration.Prepare()))
                        items!.RegisterGiftTemplates(runeReconfiguration.SourceTemplates);
                }
                // 静态根集与动态 existingIds 分两段调用，彻底消灭动态 KeyHash 缓存穿透。
                if(cashAvatarsReady)
                {
                    TryRunLegacyCatalog(isClient110,log,"CashAvatarGiftBoxes",()=>
                    {
                        _=cashAvatars!.PrepareGiftBoxes(staticAvatarBoxRoots);
                        if(existingIds.Length>0)_=cashAvatars.PrepareGiftBoxes(existingIds);
                    });
                }
                commerce.PrepareDyes(staticDyeAndAbilityRoots,items);
                if(existingIds.Length>0)commerce.PrepareDyes(existingIds,items);
                commerce.PrepareAvatarAbilityChanges(staticDyeAndAbilityRoots,items);
                if(existingIds.Length>0)commerce.PrepareAvatarAbilityChanges(existingIds,items);
                commerce.PreparePetHatches(existingIds);
                commerce.PreparePetRenames(existingIds);
            }
            if(!isClient110)
            {
                PrepareExtendedGiftDependencies();
                log.LogInformation("LocalGiftBoxesReady Boxes={Boxes} Templates={Templates} ClientUI=NOT_OBSERVED",giftBoxes,commerce.GiftTemplateIds.Count());
            }
            else
            {
                log.LogInformation("LocalGiftBoxesReady Boxes={Boxes} Templates={Templates} DeferredDependencies=true ClientUI=NOT_OBSERVED",giftBoxes,commerce.GiftTemplateIds.Count());
            }
            Phase("GiftDependencies");
            if(!isClient110)
            {
                if(TryRunLegacyCatalog(isClient110,log,"BattlePassExperience",()=>_=commerce.BattlePassExperience.Prepare(new uint[]{490709596}.Concat(commerce.GiftTemplateIds).Concat(existingIds))))
                    items!.RegisterGiftTemplates(commerce.BattlePassExperience.SourceTemplates);
                if(mileageResources is not null&&TryRunLegacyCatalog(isClient110,log,"MileageResources",()=>_=mileageResources.Prepare(new uint[]{490707939,490709750}.Concat(commerce.GiftTemplateIds))))
                    items!.RegisterGiftTemplates(mileageResources.SourceTemplates);
                if(backgroundResources is not null&&TryRunLegacyCatalog(isClient110,log,"BackgroundResources",()=>_=backgroundResources.Prepare(new uint[]{490708649}.Concat(commerce.GiftTemplateIds))))
                {
                    items!.RegisterGiftTemplates(backgroundResources.SourceTemplates);
                    log.LogInformation("LocalBackgroundResourcesReady Sources={Sources} Unsupported={Unsupported} ClientUI=NOT_OBSERVED",
                        backgroundResources.SourceTemplates.Count(),backgroundResources.UnsupportedSources.Count);
                    foreach(var source in backgroundResources.UnsupportedSources.OrderBy(row=>row.Key))
                        log.LogWarning("LocalBackgroundSourceUnsupported Template={Template} Reason={Reason}",source.Key,source.Value);
                }
                if(adventureEconomy is not null)
                    TryRunLegacyCatalog(isClient110,log,"AdventureEconomyProducts",()=>LocalAdventureEconomyResources.PrepareProducts((PvfResourceProvider)resources,adventureEconomy,items!));
            }
            var fate110=isClient110?fate?.Definition?.Client110Rewards:null;
            var fateTemplates=fate110 is null?Array.Empty<LocalItemTemplate>():fate110.Stages.Append(fate110.Challenge)
                .Append(fate110.Extreme).Select(reward=>reward.Template).DistinctBy(template=>template.TemplateId).ToArray();
            int itemCount=items!.Prepare(quests.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(commerce.TemplateIds).Concat(existingIds).Concat(LocalDungeonCatalog.TournamentRewardTemplates)
                .Concat(dungeons?.RubyResources?.TreasureIds??[]).Concat(guildRewardItems).Concat(fateTemplates.Select(t=>t.TemplateId)));
            foreach(var template in fateTemplates)
                if(items.Get(template.TemplateId)!=template)
                    throw new InvalidDataException($"110CN Fate mail and inventory templates differ for {template.TemplateId}");
            Phase("ItemTemplates");
            if(!isClient110&&ghentSpecial is not null)
            {
                TryRunLegacyCatalog(isClient110,log,"GhentSpecialRewards",()=>
                {
                    if(dungeons is not LocalDungeonCatalog nativeGhent)throw new InvalidOperationException("Ghent special rewards require prepared dungeon definitions");
                    int specialItems=ghentSpecial.Prepare(nativeGhent.PreparedDefinitions());
                    log.LogInformation("LocalGhentSpecialRewardsReady Templates={Templates} DailyLimit={Limit} Hash={Hash} ClientUI=NOT_OBSERVED",
                        specialItems,ghentSpecial.GhentDailyLimit,ghentSpecial.Hash);
                    log.LogInformation("LocalMemoryLandSpecialRewardsReady DailyLimit={Limit} ClientUI=NOT_OBSERVED",
                        ghentSpecial.DailyLimit(LocalDungeonSpecialRewardRules.MemoryLand));
                });
            }
            Phase("SpecialRewards");
            commerce.PreheatItems(quests.RewardTemplateIds.Concat(quests.MaterialTemplateIds).Concat(existingIds)
                .Where(id=>items.Get(id) is not null),cancellationToken);
            if(rentalPrepared)commerce.PreheatItems(rental!.PreparedTemplates.Select(template=>template.TemplateId),cancellationToken);
            itemCount=items.Prepare(commerce.TemplateIds);
            if(!commerce.Client110CashTemplates.IsDefaultOrEmpty)
                items.RegisterGiftTemplates(commerce.Client110CashTemplates.Where(t=>items.Get(t.TemplateId) is null));
            var staticLotteryRoots=commerce.TemplateIds.Concat(commerce.GiftTemplateIds).ToArray();
            void PrepareLotteryCatalog()
            {
                int lotteries=commerce.PrepareLottery(staticLotteryRoots,items);
                if(existingIds.Length>0)lotteries=commerce.PrepareLottery(existingIds,items);
                log.LogInformation("LocalLotteryReady Sources={Sources} Unavailable={Unavailable} ClientUI=NOT_OBSERVED",lotteries,commerce.LotteryUnavailable.Count);
            }
            if(!isClient110)PrepareLotteryCatalog();
            Phase("ItemPricesAndLottery");
            // 静态装备根集排除动态 existingIds，确保 craft-equipment-batch 永久命中固定 KeyHash 缓存。
            var existingIdSet=existingIds.Length>0?new HashSet<uint>(existingIds):null;
            uint[] staticCraftRoots=items.PreparedTemplateIds
                .Where(id=>existingIdSet is null||!existingIdSet.Contains(id))
                .Concat(LocalEquipmentCraftCatalog.TicketTemplateIds)
                .ToArray();
            if(equipmentCraft is not null)
            {
                if(oculusEquipmentReady)equipmentCraft.ConfigureMythologyTransform(oculusEquipment!);
                int craftEquipment=equipmentCraft.Prepare(staticCraftRoots);
                if(existingIds.Length>0)craftEquipment=equipmentCraft.Prepare(existingIds);
                itemCount=items.Prepare(equipmentCraft.TemplateIds);
                items.RegisterOzmaFilmVariants(equipmentCraft,equipmentCraft.TemplateIds);
                if(localStore is MySqlStateStore craftStorage)
                {
                    craftStorage.BindAmalgamationCatalog(equipmentCraft);
                    if(!isClient110&&resources is PvfResourceProvider craftResources)
                        TryRunLegacyCatalog(isClient110,log,"CondensedChaosLegacyRecovery",
                            ()=>craftStorage.BindCondensedChaosLegacyRecovery(LocalCondensedChaosLegacyRecovery.Prepare(craftResources,pvfSha256)));
                }
                if(!isClient110&&oculusEquipmentReady)
                    TryRunLegacyCatalog(isClient110,log,"EquipmentCraftTextureMythology",()=>equipmentCraft.PrepareTextureMythology(items,oculusEquipment!));
                log.LogInformation("LocalEquipmentCraftReady Equipment={Equipment} Policy=Native100Standard Upgrade=80 Forge=430 EnchantBead=272 ClientUI=NOT_OBSERVED",craftEquipment);
            }
            if(!isClient110&&expertJobs is not null)
            {
                TryRunLegacyCatalog(isClient110,log,"ExpertJobDisassembly",()=>
                {
                    expertJobs.PrepareDisassembly(staticCraftRoots);
                    if(existingIds.Length>0)expertJobs.PrepareDisassembly(existingIds);
                });
            }
            Phase("EquipmentCraft");
            // Gift, lottery and crafting acquisition can add items after the
            // merchant/old-inventory pass. Freeze sale values for those items too.
            var metadata=commerce.PrepareItemMetadata(items.PreparedTemplateIds.Concat(existingIds),items,mailPolicy,
                oculusEquipmentReady?oculusEquipment:null,cancellationToken);
            int carryCount=metadata.CarryTemplates;
            log.LogInformation("StartupTask Phase={Phase} Milliseconds={Milliseconds} ParallelGroup=ItemMetadata Concurrency=6",
                "SaleQualityAndMail",Math.Round(metadata.Milliseconds,2));
            // Worker time includes the record's shared lazy read when first needed;
            // these totals overlap and are never wall-time stage measurements.
            log.LogInformation("StartupMetadataWork PriceWorkerMilliseconds={PriceWorkerMilliseconds} QualityWorkerMilliseconds={QualityWorkerMilliseconds} MailWorkerMilliseconds={MailWorkerMilliseconds}",
                Math.Round(metadata.PriceWorkerMilliseconds,2),Math.Round(metadata.QualityWorkerMilliseconds,2),Math.Round(metadata.MailWorkerMilliseconds,2));
            if(localStore is MySqlStateStore storage)
            {
                storage.BindWeaponTemplates(items);
                storage.BindBattlePassDefinition(commerce.BattlePass);
                if(mailPolicy is not null) storage.BindAssetCarryPolicy(mailPolicy);
                if(adventureEconomy is not null)storage.BindAdventureEconomy(adventureEconomy);
                if(resources is PvfResourceProvider marriagePvf)
                    TryRunLegacyCatalog(isClient110,log,"MarriageResources",()=>storage.BindMarriageBonuses(LocalMarriageResources.Read(marriagePvf)));
                if(auctions is not null)storage.BindAuctionPolicy(auctions);
                if(guilds is not null)
                    TryRunLegacyCatalog(isClient110,log,"GuildCatalog",()=>storage.BindGuildDefinition(guilds.Definition));
                if(guildCargo is not null)storage.BindGuildCargoPolicy(guildCargo);
                if(guildGrowth is not null)
                    TryRunLegacyCatalog(isClient110,log,"GuildGrowthCatalog",()=>storage.BindGuildGrowthDefinition(guildGrowth.Definition));
                if(guildDungeons is {SupportsConquest:true})
                    TryRunLegacyCatalog(isClient110,log,"GuildDungeonCatalog",()=>storage.BindGuildDungeonResources(guildDungeons.Resources));
            }
            if(isClient110)
            {
                postListenWarmupWork=()=>
                {
                    var bgClock=System.Diagnostics.Stopwatch.StartNew();
                    var bgToken=_watchStop.Token;
                    try
                    {
                        var bgTasks=new List<Action>
                        {
                            ()=>
                            {
                                _=commerce.PrepareGiftBoxes(staticGiftRoots,items);
                                var fullDyeRoots=(cashAvatars?.TemplateIds??[]).Concat(commerce.GiftTemplateIds).Concat(commerce.TemplateIds).ToArray();
                                PrepareExtendedGiftDependencies();
                                // 静态礼盒展开后补刷一次基于最新 GiftTemplateIds 的染色/改属性/袖珍罐，
                                // 并在其后串行扫描战令经验药/积分券/背景券，消除并行竞态导致礼盒内道具漏扫。
                                commerce.PrepareDyes(fullDyeRoots,items);
                                commerce.PrepareAvatarAbilityChanges(fullDyeRoots,items);
                                _=commerce.PrepareLottery(commerce.TemplateIds.Concat(commerce.GiftTemplateIds),items);
                                if(TryRunLegacyCatalog(true,log,"BattlePassExperience",()=>_=commerce.BattlePassExperience.Prepare(new uint[]{490709596}.Concat(commerce.GiftTemplateIds).Concat(existingIds))))
                                    items!.RegisterGiftTemplates(commerce.BattlePassExperience.SourceTemplates);
                                if(mileageResources is not null&&TryRunLegacyCatalog(true,log,"MileageResources",()=>_=mileageResources.Prepare(new uint[]{490707939,490709750}.Concat(commerce.GiftTemplateIds))))
                                    items!.RegisterGiftTemplates(mileageResources.SourceTemplates);
                                if(backgroundResources is not null&&TryRunLegacyCatalog(true,log,"BackgroundResources",()=>_=backgroundResources.Prepare(new uint[]{490708649}.Concat(commerce.GiftTemplateIds))))
                                    items!.RegisterGiftTemplates(backgroundResources.SourceTemplates);
                            },
                            ()=>
                            {
                                if(deferredDungeonDropsWork is not null)
                                    deferredDungeonDropsWork();
                            },
                            ()=>
                            {
                                if(expertJobs is not null)
                                    TryRunLegacyCatalog(true,log,"ExpertJobDisassembly",()=>
                                    {
                                        expertJobs.PrepareDisassembly(staticCraftRoots);
                                        if(existingIds.Length>0)expertJobs.PrepareDisassembly(existingIds);
                                    });
                            },
                            ()=>
                            {
                                // 纯 100 级遗留副目录在后台静默预热，绝不阻塞 110CN 开服监听。
                                if(oculus is not null)
                                {
                                    TryRunLegacyCatalog(true,log,"Oculus",()=>
                                    {
                                        _=oculus.Prepare();
                                        if(oculusRewards is not null)_=oculusRewards.Prepare(oculus.Modes);
                                    });
                                }
                                if(operationHopeRewards is not null)TryRunLegacyCatalog(true,log,"OperationHopeRewards",()=>_=operationHopeRewards.Prepare());
                                if(watcherEquipment is not null)TryRunLegacyCatalog(true,log,"WatcherEquipment",()=>_=watcherEquipment.Prepare());
                                if(exile is not null&&purgatory is not null&&blackExileRewards is not null&&dungeons is LocalDungeonCatalog raidDungeons)
                                {
                                    TryRunLegacyCatalog(true,log,"BlackExile",()=>
                                    {
                                        exile.Prepare();purgatory.Prepare();
                                        var rewardDefinitions=exile.Modes.Select(mode=>mode.FinalDungeon.Dungeon)
                                            .Concat(purgatory.Modes.SelectMany(mode=>mode.Mazes).Select(maze=>maze.Dungeon))
                                            .Concat(raidDungeons.BlackPurgatoryDailyDefinitions()).ToArray();
                                        _=blackExileRewards.Prepare(rewardDefinitions);
                                    });
                                }
                                if(dungeons is LocalDungeonCatalog preparedDungeons)
                                {
                                    if(awakeningMaterials is not null)
                                        TryRunLegacyCatalog(true,log,"AwakeningMaterials",()=>awakeningMaterials.Prepare(preparedDungeons.PreparedDefinitions()
                                            .Concat(exile?.Modes.SelectMany(mode=>mode.Dungeons).Select(row=>row.Dungeon)??[]),oculus?.Modes,purgatory?.Modes));
                                    bool bgOculusEq=oculusEquipment is not null&&TryRunLegacyCatalog(true,log,"OculusEquipment",()=>_=oculusEquipment.Prepare());
                                    if(cardRewards is not null)TryRunLegacyCatalog(true,log,"FreeCardRewards",()=>_=cardRewards.Prepare(bgToken));
                                    if(paidCardRewards is not null)TryRunLegacyCatalog(true,log,"PaidCardRewards",()=>_=paidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()));
                                    if(challengePaidCardRewards is not null)TryRunLegacyCatalog(true,log,"ChallengePaidCardRewards",()=>_=challengePaidCardRewards.Prepare(preparedDungeons.PreparedDefinitions()));
                                    if(ghentSpecial is not null)TryRunLegacyCatalog(true,log,"GhentSpecialRewards",()=>_=ghentSpecial.Prepare(preparedDungeons.PreparedDefinitions()));
                                    if(bgOculusEq&&equipmentCraft is not null)
                                    {
                                        equipmentCraft.ConfigureMythologyTransform(oculusEquipment!);
                                        TryRunLegacyCatalog(true,log,"EquipmentCraftTextureMythology",()=>equipmentCraft.PrepareTextureMythology(items!,oculusEquipment!));
                                    }
                                }
                                if(localStore is MySqlStateStore bgStorage&&resources is PvfResourceProvider bgPvf)
                                {
                                    TryRunLegacyCatalog(true,log,"CondensedChaosLegacyRecovery",
                                        ()=>bgStorage.BindCondensedChaosLegacyRecovery(LocalCondensedChaosLegacyRecovery.Prepare(bgPvf,pvfSha256)));
                                    var bgAdv=RunLegacyCatalog<LocalAdventureEconomyCatalog?>(true,log,"AdventureEconomy",()=>LocalAdventureEconomyResources.Read(bgPvf),null);
                                    if(bgAdv is not null)
                                    {
                                        TryRunLegacyCatalog(true,log,"AdventureEconomyProducts",()=>LocalAdventureEconomyResources.PrepareProducts(bgPvf,bgAdv,items!));
                                        bgStorage.BindAdventureEconomy(bgAdv);
                                    }
                                }
                                if(guildDungeons is not null)
                                {
                                    TryRunLegacyCatalog(true,log,"GuildDungeonResources",()=>
                                    {
                                        if(guildDungeons.PrepareConquestAvailability()&&localStore is MySqlStateStore bgStorage)
                                            bgStorage.BindGuildDungeonResources(guildDungeons.Resources);
                                    });
                                }
                                if(evildomRewards is not null)TryRunLegacyCatalog(true,log,"EvildomWarRewards",()=>_=evildomRewards.Prepare());
                            }
                        };
                        Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism=4, CancellationToken=bgToken },bgTasks.ToArray());
                        if(!bgToken.IsCancellationRequested&&equipmentCraft is not null)
                        {
                            var extraStatic=items!.PreparedTemplateIds
                                .Where(id=>existingIdSet is null||!existingIdSet.Contains(id))
                                .Concat(LocalEquipmentCraftCatalog.TicketTemplateIds)
                                .ToArray();
                            _=equipmentCraft.Prepare(extraStatic);
                            _=items.Prepare(equipmentCraft.TemplateIds);
                            items.RegisterOzmaFilmVariants(equipmentCraft,equipmentCraft.TemplateIds);
                        }
                        // 后台预热引入的新增道具补刷一次价格/品级/邮件元数据。
                        if(!bgToken.IsCancellationRequested)
                            commerce.PrepareItemMetadata(items!.PreparedTemplateIds,items,mailPolicy,null,bgToken,concurrency:4);
                        log.LogInformation("PostListenWarmupComplete Milliseconds={Milliseconds}",Math.Round(bgClock.Elapsed.TotalMilliseconds,2));
                        if(!bgToken.IsCancellationRequested&&resources is PvfResourceProvider preparedResources)
                        {
                            var flushClock=System.Diagnostics.Stopwatch.StartNew();
                            preparedResources.FlushPreparationCache(pruneUnusedCategories: true);
                            var cache=preparedResources.PreparationCacheInfo;
                            var pruned=preparedResources.PreparationCachePruned;
                            log.LogInformation("PvfPreparationCache Entries={Entries} Bytes={Bytes} Hits={Hits} Misses={Misses} PrunedEntries={PrunedEntries} PrunedBytes={PrunedBytes} Skipped={Skipped} AsyncFlushMilliseconds={FlushMs}",
                                cache.Entries,cache.Bytes,cache.Hits,cache.Misses,pruned.Entries,pruned.Bytes,preparedResources.PreparationCacheSkipped,Math.Round(flushClock.Elapsed.TotalMilliseconds,2));
                        }
                    }
                    catch(OperationCanceledException) when(bgToken.IsCancellationRequested) { }
                    catch(Exception bgError)
                    {
                        log.LogWarning(bgError,"PostListenWarmupFailed");
                    }
                    finally
                    {
                        // Never pin a failed warmup's scratch data for the lifetime of the service.
                        if (isClient110 && resources is PvfResourceProvider pvf) ReleaseStartupCaches(pvf);
                    }
                };
            }
            var battlePassSchedule=commerce.BattlePass?.Schedule;
            log.LogInformation("LocalBattlePassReady Defined={Defined} StartsAt={StartsAt} EndsAt={EndsAt} ActiveAtStartup={ActiveAtStartup}",
                commerce.BattlePass is not null,battlePassSchedule?.StartsAt??0,battlePassSchedule?.EndsAt??0,
                battlePassSchedule?.Active(DateTimeOffset.UtcNow)??false);
            log.LogInformation("LocalMailCarryPolicyReady Templates={Templates} PlayerMail=SameAccount BagCapacity=Persisted ClientUI=NOT_OBSERVED",carryCount);
            cancellationToken.ThrowIfCancellationRequested();
            Phase("QualityAndMail");
            foreach(var townResource in towns!.ResourceProbes)
                log.LogInformation("LocalTownResourceReady {Path} {Bytes} {Sha256}",townResource.Path,townResource.Bytes,townResource.Sha256);
            log.LogInformation("LocalEntryReady Account=local Templates={Count} Tutorial=LocalDirectTown OtherGameplay=PENDING ClientUI=NOT_OBSERVED",count);
            var metadataNotes=towns!.MetadataNotes;
            if(!metadataNotes.IsEmpty)
                log.LogInformation("LocalTownMetadataSummary VirtualMovableArea={VirtualMovableArea} ArrivalOffset={ArrivalOffset} CanTeleport={CanTeleport} Total={Total}",
                    metadataNotes.Count(note=>note.Tag=="virtual movable area"),
                    metadataNotes.Count(note=>note.Tag=="town movable area arrival offset"),
                    metadataNotes.Count(note=>note.Tag=="can teleport"),
                    metadataNotes.Length);
            var protocolNotes=towns.ProtocolNotes;
            if(!protocolNotes.IsEmpty)
                log.LogInformation("LocalTownProtocolBoundarySummary CompletedQuestPhase={CompletedQuestPhase} DungeonSelector={DungeonSelector} PopupWindow={PopupWindow} ImportedAssets={ImportedAssets} ReservedDestination={ReservedDestination} TeleportAreaOption={TeleportAreaOption} Other={Other} Total={Total}",
                    protocolNotes.Count(note=>note.Category=="completed-quest-phase"),
                    protocolNotes.Count(note=>note.Category=="dungeon-selector"),
                    protocolNotes.Count(note=>note.Category=="popup-window"),
                    protocolNotes.Count(note=>note.Category=="imported-map-assets"),
                    protocolNotes.Count(note=>note.Category=="reserved-destination"),
                    protocolNotes.Count(note=>note.Category=="teleport-area-option"),
                    protocolNotes.Count(note=>note.Category is not ("completed-quest-phase" or "dungeon-selector" or "popup-window" or "imported-map-assets" or "reserved-destination" or "teleport-area-option")),
                    protocolNotes.Length);
            var inactiveActivities=towns.InactiveActivityNpcs
                .Concat(commerce?.InactiveActivityNpcs??[])
                .GroupBy(note=>note.Npc)
                .Select(group=>group.First())
                .OrderBy(note=>note.Npc)
                .ToArray();
            if(inactiveActivities.Length>0)
                log.LogInformation("LocalInactiveActivityNpcSummary DistinctNpcs={DistinctNpcs} DistinctActivities={DistinctActivities} Activities={Activities}",
                    inactiveActivities.Length,
                    inactiveActivities.Select(note=>note.ActivityId).Distinct().Count(),
                    string.Join(',',inactiveActivities.Select(note=>note.ActivityId).Distinct().Order()));
            var mergedSceneGaps=TownStartupDiagnostics.MergeSceneAndRoutingGaps(towns.CatalogGaps,commerce?.SceneGaps??[]);
            foreach(var gap in mergedSceneGaps)
                log.LogWarning("LocalTownRoutingGap Town={Town} Area={Area} Areas={Areas} Affected={Affected} Path={Path} Reason={Reason}",
                    gap.Town,gap.Area,gap.Areas,gap.Affected,gap.Path,gap.Reason);
            log.LogInformation("LocalTownRoutesReady Towns={Towns} DeclaredAreas={Declared} PreparedAreas={Count} RouteDeclarations={Routes} Gaps={Gaps} MetadataNotes={MetadataNotes} ProtocolNotes={ProtocolNotes} SeriaWarp=QualifiedXuiMenu CollisionGeometry=PENDING",
                towns.TownCount,towns.DeclaredAreaCount,townCount,towns.DeclaredRouteCount,mergedSceneGaps.Length,metadataNotes.Length,protocolNotes.Length);
            log.LogInformation("LocalDungeonCatalogReady PreparedDefinitions={Count} Scope=OrdinaryRooms CombatSource={Source} ClientUI=NOT_OBSERVED",dungeonCount,dungeonExperience is null?"Disabled":"ClientDelegated");
            log.LogInformation("LocalGameplayCatalogReady Skills={Skills} Quests={Quests} Commerce={Commerce} Items={Items} ClientUI=NOT_OBSERVED",skillCount,questCount,commerceCount,itemCount);
            if(commerce is not null)
            {
                log.LogInformation("LocalTownCommerceReady Towns={Towns} Areas={Areas} Merchants={Merchants} Shops={Shops} SharedShopPlacements={SharedShopPlacements} InactiveActivityNpcs={InactiveActivityNpcs}",
                    commerce.TownCount,commerce.AreaCount,commerce.MerchantCount,commerce.ShopCount,commerce.SharedShopPlacementCount,commerce.InactiveActivityNpcs.Length);
                foreach(var gap in commerce.MerchantGaps)
                    log.LogWarning("LocalCommerceMerchantGap Npc={Npc} Shop={Shop} Stage={Stage} Path={Path} References={References} Reason={Reason}",
                        gap.Npc,gap.Shop,gap.Stage,gap.Path,gap.References,gap.Reason);
            }
            log.LogInformation("LocalFateReady Layouts={Layouts} Enabled={Enabled} ClientUI=NOT_OBSERVED",fateLayouts,fate?.Definition is not null);
            if(fate110 is not null)
                log.LogInformation("LocalFate110Ready Stages={Stages} Challenge={Challenge} Extreme={Extreme} ClientUI=NOT_OBSERVED",
                    fate110.Stages.Length,fate110.Challenge.Template.TemplateId,fate110.Extreme.Template.TemplateId);
            log.LogInformation("LocalFateExchangeReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateExchangeCount!=0,fateExchange?.Definition?.Offers.Count??0);
            log.LogInformation("LocalFateRewardBoxesReady Enabled={Enabled} Products={Products} ClientUI=NOT_OBSERVED",fateRewardBoxCount!=0,fateRewardBoxes?.Definition?.Boxes.Count??0);
        }
        Phase("CatalogDiagnostics");
        if(postListenWarmupWork is null&&resources is PvfResourceProvider preparedResources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            preparedResources.FlushPreparationCache(pruneUnusedCategories: true);
            var cache=preparedResources.PreparationCacheInfo;
            var pruned=preparedResources.PreparationCachePruned;
            log.LogInformation("PvfPreparationCache Entries={Entries} Bytes={Bytes} Hits={Hits} Misses={Misses} PrunedEntries={PrunedEntries} PrunedBytes={PrunedBytes} Skipped={Skipped}",
                cache.Entries,cache.Bytes,cache.Hits,cache.Misses,pruned.Entries,pruned.Bytes,preparedResources.PreparationCacheSkipped);
            if (isClient110) ReleaseStartupCaches(preparedResources);
        }
        Phase("CacheFlush");
        await RequireStorageOwnershipAsync(cancellationToken);
        if(raidRecovery is not null)await raidRecovery(cancellationToken);
        await server.StartAsync(cancellationToken);
        await ClientLaunchPreparation.WriteReadyAsync(root,server,localStore!=null,cancellationToken,
            runtimeLog?.RunId,runtimeLog?.EventsPath,localGmCommands,databaseId,pvfSha256,
            raidLobbiesEnabled:raidRecovery is not null,raidRecoveryComplete:raidRecovery is not null);
        Phase("ListenAndReady");
        _watch=Task.WhenAll(WatchAsync(),WatchStorageAsync());
        if(postListenWarmupWork is not null)
            _postListenWarmup=Task.Run(postListenWarmupWork);
        log.LogInformation("FoundationReady LocalEntry={LocalEntry} OtherGameplay=PENDING ClientUI=NOT_OBSERVED",localStore!=null);
    }
    private void ReleaseStartupCaches(PvfResourceProvider provider)
    {
        var released = provider.ReleaseStartupCaches();
        log.LogInformation("PvfStartupCachesReleased TextSnapshotBytes={TextBytes} PreparedBudgetBytes={PreparedBytes}",
            released.TextBytes, released.PreparedBytes);
    }

    private async Task WatchAsync()
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var window = new ServiceWatchWindow(Environment.TickCount64, GC.GetTotalPauseDuration().Ticks / TimeSpan.TicksPerMillisecond,
            server.PartyTcpDroppedWrites, server.PartyUdpSendErrors);
        try
        {
            while (await timer.WaitForNextTickAsync(_watchStop.Token))
            {
                if (File.Exists(stopFile)) { lifetime.StopApplication(); return; }
                var sample = window.Sample(Environment.TickCount64, GC.GetTotalPauseDuration().Ticks / TimeSpan.TicksPerMillisecond,
                    server.PartyTcpDroppedWrites, server.PartyUdpSendErrors);
                if (sample is { } s)
                    log.LogWarning("ServiceWatchDelay WindowMs={WindowMs} LongGaps={LongGaps} MaxGapMs={MaxGapMs} SinceGapMs={SinceGapMs} GcPauseMs={GcPauseMs} PartyTcpDroppedWrites={TcpDrops} PartyUdpSendErrors={UdpErrors}",
                        s.WindowMs, s.LongGaps, s.MaxGapMs, s.SinceGapMs, s.GcPauseMs, s.TcpDrops, s.UdpErrors);
            }
        }
        catch(OperationCanceledException) when(_watchStop.IsCancellationRequested) { }
    }

    private async Task WatchStorageAsync()
    {
        if (store is not MySqlStateStore)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var token = _watchStop.Token;
        try
        {
            while (await timer.WaitForNextTickAsync(token))
                await RequireStorageOwnershipAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            log.LogError("MySqlWriterOwnershipLost FailureType={FailureType}", error.GetType().Name);
            _storageWatchFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
            lifetime.StopApplication();
        }
    }

    private async Task RequireStorageOwnershipAsync(CancellationToken token)
    {
        if (store is MySqlStateStore database)
            await database.RequireWriterOwnershipAsync(token);
        if (counterStore is MySqlStateStore testDatabase)
            await testDatabase.RequireWriterOwnershipAsync(token);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _watchStop.Cancel();
        await Task.WhenAll(_watch,_postListenWarmup);
        await server.StopAsync();
        File.Delete(ClientLaunchPreparation.ReadyPath(root));
        _watchStop.Dispose();
        _storageWatchFailure?.Throw();
    }
}
