using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN mixed story late boss rules require cleared base room and new terminal death",MixedStoryLateBossRules);
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("S9A1_MYSQL_TEST_CONFIG")))
            yield return("110CN mixed story late boss reaches one settlement and preserves normal rooms",MixedStoryLateBoss);
        yield return("Special-card receipt templates retain historical inventory flag shapes across login",SpecialCardInventoryFlagHistory);
        yield return("110CN B28 card paid receipt accepts only complete current and pre-rental shapes",PaidCardHistoryRules);
        yield return("110CN B32 dungeon card rewards verify quick fixed and account slots against the template",CardDestinationRules);
        yield return("Memory Land all six named kill orders reserve the surviving boss and hide its original spawn without shifting actors",MemoryLandRouteRules);
        yield return ("Storm card gold multiplier covers normal hidden scope zero overflow policy source and unchanged items cost",StormCardGoldRules);
        foreach(var test in ClearExperienceRuleCases())yield return test;
        yield return ("Dungeon settlement native packet vectors and empty-card layout",Wire);
        yield return("110CN jungle 3199 only excludes the scripted Isadora for its four quest adds",JungleCleanupDependencies);
        yield return("Dungeon 92 haze city ending movie boss counts as boss-room cleanup",HazeCityEndingMovieBossCleanup);
        yield return("Dungeon self-inflicted death of a known bomb template cleans its own room",SelfInflictedDeathCleanup);
        yield return("Dungeon empty boss room after earlier deaths still synthesizes its actor0 confirmation",DungeonClearEmptyBossAfterEarlierDeaths);
        yield return("Dungeon cinema layer map satisfies the arena clear-map objective",DungeonArenaCinematicLayerAdvancesClearMap);
        yield return("Sky tower registered combat layer reserves its longest range before later rooms",SkyTowerActorRanges);
    }
    internal const string StormWrathReturnCase="110CN Storm Wrath no-card manual automatic and skip completion refresh return controls without rewards or unrelated notices";
    internal const string StormWrathMenuCase="110CN Storm Wrath C70 refreshes menu after layout and replay without rewards or exit side effects";
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} pvf && Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile)
            yield return("110CN Chaos Gate Q12391 real layered boss completes exactly once without movie actors",()=>ChaosGateLayeredEnding(pvf,profile));
        yield return (StormWrathReturnCase,StormWrathReturnAfterCardCompletion);
        yield return (StormWrathMenuCase,StormWrathMenuAfterLayout);
        yield return("Dungeon rental clear real TCP balance notification replay and town exit retain one star",()=>FreeGoldTcp(false,rentalClear:true));
        yield return("Dungeon rental clear awards once caps shared points excludes restricted clears and rolls back with settlement",RentalClearRewards);
        yield return("Ordinary dungeon MySQL cold checkpoint retains death pickup and settlement uniqueness across owners",OrdinaryCheckpointTransactions);
        yield return("Ordinary dungeon actual PVF Sky checkpoints restore prepared rooms and reject changed sources",OrdinaryCheckpointSkyResources);
        yield return("Ending cinematic actual PVF base death persists map objective and permits cold quest claim",EndingCinematicActualFlow);
        foreach(var test in EndingCinematicResourceTests.FullCases())yield return test;
        yield return("Aventus12424 approach room three committed deaths open the next door without final movie",AventusApproachRoom);
        yield return("Aventus12424 real TCP preserves both deferred move sequences and cached return scene",AventusStoryTcp);
        yield return("Aventus12424 boss movie waits for committed deaths in both directions and final cleanup completes quest once",AventusStoryFlow);
        yield return("Aventus12424 actual PVF retains both combat actors and binds the final movie cleanup",ActualAventusStoryResources);
        yield return("Memory Land actual PVF all six named kill orders preserve source mobs and select exactly one final boss",ActualMemoryLandRouteRules);
        yield return("Memory Land two named kills hide the third source and persist final boss settlement without duplicate experience",MemoryLandRouteTransactions);
        yield return("Sky tower finale336 movie removal preserves quest until independent battle deaths and settlement with replay",SkyTowerFinaleFlow);
        yield return("Sky tower finale336 actual PVF quest12320 retains five battle spawns and disjoint actor ranges",ActualSkyTowerFinaleResources);
        yield return("Sky tower opening actual PVF maze0 preserves four battle spawns and disjoint actor ranges",ActualSkyTowerOpeningResources);
        yield return("Sky tower opening base and battle layer persist independent deaths and block doors until cleared with replay return and settlement",SkyTowerOpeningFlow);
        yield return ("Operation Hope mission and clear card rollback replay and cold asset receipt",OperationHopeRewardTransactions);
        foreach(var test in FarmingCountCases())yield return test;
        yield return("Ghent special count remains read only and rejects a replaced owner",GhentSpecialCountReadOnly);
        yield return ("Storm Lane Iolite death and pickup share rollback replay and cold inventory receipt guarantees",StormMineralTransactions);
        yield return ("Storm card gold multiplier freezes free paid result rollback replay claims and cold recovery",StormCardGoldTransactions);
        yield return ("Storm card gold multiplier preserves legacy frozen hidden route card amounts",StormCardGoldLegacy);
        yield return ("Storm introduction battle layer defers until committed base deaths and preserves rollback replay return and settlement",StormIntroductionSynthetic);
        yield return("Dungeon settlement oversized receipt history reuses committed snapshots through result cards return rollback and reconnect",OversizedReceiptHistory);
        foreach(var test in ClearExperienceMySqlCases())yield return test;
        yield return ("Dungeon settlement SQL rollback and uncertain-commit recovery",Failures);
        yield return ("Dungeon settlement exit confirmation and stale-run fences",Exit);
        yield return("Dungeon late layout after an unfinished run return preserves TCP recovery without a result receipt",UnfinishedReturnCallbacksTcp);
        yield return("Dungeon card callbacks reject selector and transfer recovery without a committed dungeon return",UnrelatedRecoveryRejectsCardCallbacks);
        yield return("Dungeon retry and select-other late previews preserve the next real TCP entry",async()=>{await RetryTcp(0);await RetryTcp(1);});
        yield return ("Dungeon free-card TCP claim and replay",FreeGoldTcp);
        yield return ("Dungeon paid-card TCP claim and replay",PaidRewardTcp);
        yield return ("Dungeon empty paid-card rollback and recovery",EmptyPaidFailures);
        yield return("Aganzo spice terminal real TCP commits quest projection before pending boss confirmation and settlement",()=>AganzoSpiceTcp(false));
        yield return("Aganzo player-owned spice report commits task progress and releases pending settlement",()=>AganzoSpiceTcp(true));
        yield return("Ruel3232 visible movie deaths preserve zero rewards rollback replay and real TCP room transition",()=>RuelEscortOpening(false));
        yield return("110CN jungle 3199 removes all four adds after the combat boss",()=>JungleBossCleanup(4));
        yield return("110CN jungle 3199 drains early cleanup after the combat boss",()=>JungleBossCleanup(4,early:true));
        yield return("110CN jungle 3199 removes the last add after the combat boss",()=>JungleBossCleanup(1));
        yield return("110CN jungle 3199 retains normal boss last settlement",()=>JungleBossCleanup(0));
        yield return("Dungeon treant breeding boss room native reason7 add cleanup reaches settlement",TreantBreedingBossCleanup);
        yield return("Dungeon equipment movement allows living loaded combat while preserving loading recovery and cargo restrictions",ClearedEquipmentGates);
        yield return("Dungeon combat and cleared equipment TCP wear unequip occupied swap replay SQL rollback and cold reload preserve receipts",ClearedEquipmentTcp);
        yield return("Dungeon equipment TCP retains actor and scene across swap unequip replay and adjacent room loading",EquipmentRoomTcp);
        yield return("Dungeon 85 counter attack fleeing soldiers commit uncredited script removal",CounterAttackFleeCleanup);
        yield return("Dungeon 141 dummy-only boss room self-dependent reason7 cleanup reaches settlement",DummyOnlyBossRoomCleanup);
        yield return("Dungeon client local helper final blow keeps the player statistics alive",PlayerAssistedKillReport);
        yield return("Dungeon 3190 palace of load ending movie boss counts as boss-room cleanup",PalaceOfLoadEndingBossCleanup);
        yield return("Dungeon fake boss and scripted all-Type0 boss rooms clear without a Type3 spawn",DungeonClearEvidenceRules);
        yield return("Dungeon clear fake boss 75100 counts its committed kill as the clear and accepts its victim confirmation",DungeonClearFakeBoss);
        yield return("Dungeon clear placeholder boss rooms settle through their committed dummy kill",DungeonClearPlaceholderBoss);
        yield return("Dungeon 13 quest3171 story boss precise binding rejects unbound bosses and wrong context",GolemStoryBossPreciseBinding);
        yield return("Dungeon 13 quest3171 actual PVF story boss removal accepts 50094 and rejects 59521 with replay stability",GolemStoryBossActual);
        yield return("Dungeon 15 maze5 quest3190 city lord ending boss precise binding rejects every wrong context",CityLordEndingBossPreciseBinding);
        yield return("Dungeon 15 quest3190 city lord ending boss reaches zero-reward settlement with replay stability",CityLordEndingBossSettlement);
        yield return("Dungeon clear placeholder boss with ordinary adds still counts as its committed dummy kill",DungeonClearPlaceholderMixed);
        yield return("Dungeon single Type0 scripted boss marker counts as its committed clear",DungeonClearScriptedBossMarker);
        yield return("Dungeon 312 lone Type3 boss killed by script accepts zero-row reason7 and settles",DungeonScriptedBossKill);
        yield return("Dungeon 291100308 dark city cinematic Type3 boss accepts zero-row reason7 and settles",DungeonDarkCityCinematicBoss);
        yield return("Dungeon 291100317 royal casino cinematic Type3 boss accepts zero-row reason7 and settles",DungeonRoyalCasinoScriptedBoss);
        yield return("Dungeon 100002481 chaos throne final boss accepts its bound zero-row reason7 and settles",DungeonChaosThroneScriptedBoss);
        yield return("Dungeon all-nonblocking dummy boss room settles through its own committed receipt",DungeonNonBlockingDummyBossSettlement);
        yield return("Dungeon 291100373 SniffK story removal clears the non-boss room",DungeonSniffKStoryRemoval);
        yield return("Dungeon 291100373 second story room removals clear before the boss door",DungeonSniffKSecondStoryRoom);
        yield return("Dungeon 9610 arena ending dummy is non-blocking so the boss kill clears the run",DungeonArenaEndingDummyNonBlocking);
        yield return("Dungeon 291100420 scripted AIC boss removal clears and settles",DungeonScriptedAicBoss);
        yield return("Dungeon 291100421 scripted palace boss removal clears and settles",DungeonScriptedPalaceBoss);
        yield return("Dungeon 291100423 story arc cleanup reopens the room and ignores companion removals",DungeonStoryArcCleanupAndCompanion);
        yield return("Dungeon 291100434 scripted oculus boss removal clears and settles",DungeonScriptedOculusBoss);
        yield return("Dungeon 100000326 scripted moving boss cleanup reopens the room",DungeonSkyCastleScriptedCleanup);
        yield return("Sky tower loaded combat layer C117 then C46 preserves its committed boss dependencies",()=>SkyTowerSettlement(false));
        yield return("Sky tower mixed base cleanup and combat layer boss retain their original receipt maps",()=>SkyTowerSettlement(true));
        yield return("Dungeon 5114 transformed first-phase boss removal satisfies dummy cleanup and settles",DungeonTransformedBossRemoval);
        yield return("Dungeon scripted empty boss room settles through a synthesized actor0 confirmation",ScriptedClearSettlement);
        yield return("Dungeon crystal vein146 scripted clear settles through the synthesized actor0 confirmation",CrystalVein146ScriptedClear);
        yield return("Dungeon 236 Anton upper Type0 body script removal clears once the boss receipt exists",AntonTowerUpperCleanup);
        foreach(var test in CardTimeoutCases())yield return test;
        yield return("Automatic free card real MySQL preserves direct bag or mails overflow once",AutomaticOverflowMailAcceptance);
        yield return("110CN B28 card MySQL replays pre-rental settlement and paid claim without another charge",PaidCardHistoryReplay);
        yield return("110CN B32 dungeon MySQL paid consumables split into quick slots and replay without charging twice",PaidQuickSlotReplay);
        yield return("Wisdom story battle layer terminal quest proof rollback replay settlement and return",WisdomStorySynthetic);
        yield return("Wisdom story deferred layer rollback stale request and room return",()=>WisdomStorySynthetic(true));
        yield return("Wisdom story early layer TCP waits for committed death and preserves sequence",WisdomStoryDeferredTcp);
        yield return("Dungeon nonblocking deferred boss cleanup drains after boss clear and late settlement reason7 cleanup is ignored",NonBlockingDrainAndLateSettlementCleanup);
    }
    private static Task Wire()
    {
        var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,0x1234);BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),403);confirmation[38]=77;
        var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation);Check.Equal((ushort)403,boss.Actor);Check.Equal((ushort)0x1234,boss.ReportedOwnerKey);Check.Bytes(confirmation,boss.CompleteBody.ToArray());
        foreach(int bad in new[]{0,38,40})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(new byte[bad]));
        confirmation[4]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));confirmation[4]=0;
        confirmation[12]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));
        foreach(int size in new[]{42,46,49,53,60})
        {var body=new byte[size];body[10]=23;var play=LocalDungeonSettlementPackets.ReadPlayResult(body);Check.Equal((byte)23,play.RankPoint);Check.Bytes(body,play.CompleteBody.ToArray());}
        foreach(int size in new[]{0,41,43,44,45,47,48,46+7*256})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadPlayResult(new byte[size]));
        Check.Bytes([1,1,147,1],LocalDungeonSettlementPackets.BossConfirmed(403));Check.Bytes([1,0,147,1],LocalDungeonSettlementPackets.ObjectConfirmed(403));
        Check.Bytes([0,0],LocalDungeonSettlementPackets.ConfirmationRejected());Check.Bytes([0],LocalDungeonSettlementPackets.Entry());
        Check.Bytes(Convert.FromHexString("00443322110017010134124433221100"),LocalDungeonSettlementPackets.PlayResult(0x1234,0x11223344,23));
        var expectedProfile=new byte[91];Convert.FromHexString("026400000000000000000000000700070003000300").CopyTo(expectedProfile,0);
        Check.Bytes(expectedProfile,LocalDungeonSettlementPackets.CharacterState(2,100,7,3));
        // Independent fixed offsets documented by the native consumer, not another builder.
        var expectedReward=new byte[269];expectedReward[139]=1;expectedReward[159]=1;expectedReward[203]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(143),20);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(147),30);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(151),40);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(205),100);
        var reward=LocalDungeonSettlementPackets.ClearReward(10,20,30,40);Check.Bytes(expectedReward,reward);
        Check.Bytes(GoldRewardVector(10,20,30,40,0x11223344),LocalDungeonSettlementPackets.ClearReward(10,20,30,40,0x11223344));
        var saturatedReward=new byte[269];saturatedReward[139]=1;saturatedReward[159]=1;saturatedReward[203]=1;saturatedReward[143]=1;
        Convert.FromHexString("FFFFFFFF").CopyTo(saturatedReward,205);
        Check.Bytes(saturatedReward,LocalDungeonSettlementPackets.ClearReward(uint.MaxValue,1,0,0));
        Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),LocalDungeonSettlementPackets.CardLayout(144));
        Check.Bytes(EmptyCardVector(true,false),LocalDungeonSettlementPackets.FreeCard());
        Check.Bytes(EmptyCardVector(true,true),LocalDungeonSettlementPackets.FreeCard(true));
        Check.Bytes(EmptyCardVector(false,true),LocalDungeonSettlementPackets.EmptyPaidCard());
        Check.Bytes(EmptyCardVector(true,true),LocalDungeonSettlementPackets.EmptyPaidCard(true));
        foreach(var (body,automatic,paid) in new (byte[],bool,bool)[]{([0],true,false),([0,0],false,false),([1,0],false,true)})
        {
            var selection=LocalDungeonSettlementPackets.ReadCard(body);
            Check.Equal((byte)0,selection.Member);Check.Equal(automatic,selection.Automatic);Check.Equal(paid,selection.Paid);
            Check.Bytes(body,selection.CompleteBody.ToArray());
        }
        foreach(byte[] invalid in new byte[][]{[],[1],[0,1],[1,1],[2,0],[255,0],[0,0,0],[1,0,0]})
            Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadCard(invalid));
        foreach(byte option in new byte[]{0,1,2,3}){var exit=LocalDungeonSettlementPackets.ReadExit([1,option,99]);Check.Equal(option,exit.Option);Check.Bytes([1,1,option],LocalDungeonSettlementPackets.Exit(1,option));}
        // Native menu-option synchronization writes action2, option, fixed01.
        // The independent020201 vector caused the observed post-clear refusal.
        foreach(byte option in new byte[]{0,1,2,3})
        {
            byte[] body=[2,option,1];var confirmed=LocalDungeonSettlementPackets.ReadExit(body);
            Check.Equal((byte)2,confirmed.Action);Check.Equal(option,confirmed.Option);Check.Bytes(body,confirmed.CompleteBody.ToArray());
            Check.Bytes([1,2,option],LocalDungeonSettlementPackets.Exit(2,option));
        }
        foreach(byte[] invalid in new byte[][]{[],[1],[0,0],[1,4],[1,0,0,0],[2],[2,0],[2,0,0],[2,0,2],[2,4,1],[2,0,1,0],[3,2,1]})
            Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadExit(invalid));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmpty([0]));return Task.CompletedTask;
    }
    private static Task Experience()
    {
        var levels=LocalDungeonExperienceCatalog.Parse("#PVF_File\n1 229\n2 200\n3 300\n10 1000\n");
        Check.Equal(229U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1));
        Check.Equal(458U,LocalDungeonExperienceCatalog.Reward(levels,1,1,1,1));
        Check.Equal(687U,LocalDungeonExperienceCatalog.Reward(levels,1,1,2,1));
        Check.Equal(916U,LocalDungeonExperienceCatalog.Reward(levels,1,1,3,1));
        Check.Equal(336U,LocalDungeonExperienceCatalog.Reward(levels,3,1,0,1));
        Check.Equal(114U,LocalDungeonExperienceCatalog.Reward(levels,1,6,0,1));
        Check.Equal(11U,LocalDungeonExperienceCatalog.Reward(levels,1,8,0,1));
        Check.Equal(50U,LocalDungeonExperienceCatalog.Reward(levels,10,1,0,0.1m));
        Check.Equal(1U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,0.001m));
        Check.Equal(457U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1.999m));
        Check.Equal(64906U,LocalDungeonExperienceCatalog.Parse("255 48846 256 49182 300 64906")[300]);
        foreach(string malformed in new[]{"","1","1 0","1 229 1 230","65536 2","1 -2","1 2.5","[unexpected]\n1 2","0 0"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Parse(malformed));
        foreach(var input in new (uint Monster,uint Player,uint Type,decimal Rate)[]{(4,1,0,1),(0,1,0,1),(1,0,0,1),(1,1,4,1),(1,1,0,0),(1,1,0,-1)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Reward(levels,input.Monster,input.Player,input.Type,input.Rate));
        return Task.CompletedTask;
    }
    private sealed class Exp : ILocalDungeonExperienceCatalog
    {public string Hash=>new('B',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>20*(type+1);}
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlTestDatabase Database;
        public required MySqlWriteLease Lease;
        public required MySqlStateStore Store;
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;
        public required LocalDungeonState Run;
        public ILocalQuestCatalog Quests=new LocalGameplayRulesTests.QuestCatalog();
        public LocalDungeonSettlementState? Settlement;
        public LocalDungeonPendingConfirmationState Pending=LocalDungeonPendingConfirmationState.Empty;
        public LocalTownRecovery? Recovery;
        public LocalDungeonActorSpace? ActorSpace;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
                .Add(typeof(LocalDungeonState),Run).SetItem(typeof(LocalDungeonSettlementState),Settlement??LocalDungeonSettlementState.Empty)
                .SetItem(typeof(LocalDungeonPendingConfirmationState),Pending)
                .SetItem(typeof(LocalTownRecovery),Recovery??LocalTownRecovery.Empty)
                .SetItem(typeof(LocalDungeonActorSpace),ActorSpace??new LocalDungeonActorSpace(Account.OwnerGuid))));
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;
            var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;case LocalDungeonState r:Run=r;break;case LocalDungeonSettlementState s:Settlement=s;break;case LocalDungeonPendingConfirmationState p:Pending=p;break;case LocalTownRecovery r:Recovery=r;break;case LocalDungeonActorSpace a:ActorSpace=a;break;}
            return actual;
        }
        public Task<MySqlConnection> OpenSqlAsync(CancellationToken token=default)
            =>Database.Factory.OpenAsync(token,dedicated:true);
        public async Task<MySqlStateStore> ColdStoreAsync()
        {
            await Database.Factory.ClearPoolAsync();
            return new MySqlStateStore(Lease);
        }
        public async Task CheckStoppedServerStorageAsync()
        {
            await Database.Factory.ClearPoolAsync();
            await using var db=await OpenSqlAsync();using var command=db.CreateCommand();
            command.CommandText="SELECT COUNT(*) FROM s9a1_storage_state WHERE writer_generation=@generation AND writer_connection=IS_USED_LOCK(@name)";
            command.Parameters.AddWithValue("@generation",Lease.Generation);
            command.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(Database.Factory));
            Check.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        }
        private async Task<ulong?> WriterConnectionAsync()
        {
            await using var db=await OpenSqlAsync();using var command=db.CreateCommand();
            command.CommandText="SELECT IS_USED_LOCK(@name)";
            command.Parameters.AddWithValue("@name",MySqlSchemaMigrations.LockName(Database.Factory));
            object? value=await command.ExecuteScalarAsync();
            return value is null or DBNull?null:Convert.ToUInt64(value);
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Lease.DisposeAsync();
                Check.Equal<ulong?>(null,await WriterConnectionAsync());
            }
            finally{await Database.DisposeAsync();}
        }
    }
    private static async Task<Fixture> Seed(string name,LocalDungeonRoom? room=null,ulong initialExperience=0,
        ILocalQuestCatalog? quests=null,Guid? owner=null,CancellationToken token=default,ILocalAssetCarryPolicy? carryPolicy=null,uint dungeonId=3,byte job=0)
    {
        var database=await MySqlTestDatabase.CreateAsync(token);MySqlWriteLease? lease=null;
        try
        {
            lease=await MySqlLocalEntryTests.Activate(database);
            var store=new MySqlStateStore(lease);
            if(carryPolicy is not null)store.BindAssetCarryPolicy(carryPolicy);
            await store.InitializeLocalEntryAsync(token);LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),token)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){write.Commit();account=write.Proposed;}
            quests??=new LocalGameplayRulesTests.QuestCatalog();
            var template=new CommerceIntegrationTests.Characters().Get(0)! with {Job=job,Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Progression=new(initialExperience,7,3,0,144,156,20261011,100,80),
                    Quests=LocalQuestState.Empty with {Active=quests.All.ToImmutableDictionary(q=>q.Id,
                        q=>new LocalActiveQuest(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
            using(var write=await store.PrepareCreateAsync(account,"结算夹具",template,1,token)){write.Commit();account=write.Proposed;}
            // Settlement scenarios define a zero-coin baseline in this isolated fixture.
            await using(var db=await database.Factory.OpenAsync(token,dedicated:true))
            {
                using var command=db.CreateCommand();command.CommandText="UPDATE local_entry_characters SET coin=0 WHERE id=@id";
                command.Parameters.AddWithValue("@id",account.Characters[0].Id);
                Check.True(await command.ExecuteNonQueryAsync(token)==1,$"Settlement fixture {name} did not initialize its zero-coin balance");
            }
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,token)){write.Commit();account=write.Proposed;}
            room??=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3)]);
            var definition=new LocalDungeonDefinition(dungeonId,1,0,0,0,room){ResourceHash=new('A',64),ExperienceMultiplier=1};
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[dungeonId],definition,123)
                {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            return new(){Database=database,Lease=lease,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,token),Run=run,Quests=quests};
        }
        catch
        {
            try{if(lease is not null)await lease.DisposeAsync();}
            finally{await database.DisposeAsync();}
            throw;
        }
    }
    private static LocalDungeonDeathCommand Death(uint actor,ushort owner,byte opaque=0,byte rows=0)
    {
        var body=new byte[74+14*rows];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=rows;body[^1]=opaque;
        return new(actor,owner,body.ToImmutableArray());
    }
    private static ValueTask<CommandEffect> Combat(Fixture f,LocalDungeonDeathCommand command,bool enabled=true,ILocalDungeonDropCatalog? drops=null)
        =>new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),enabled,drops).ExecuteAsync(command,f.Context,default);
    private static async Task Kill(Fixture f,ushort actor)
    {
        var effect=await Combat(f,Death(actor,f.Account.Selected!.Id));
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected combat preparation");f.Apply(effect);
    }
    internal static LocalDungeonBossConfirmationCommand Confirmation(ushort actor,ushort owner,byte opaque=0)
    {var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body,owner);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),actor);body[38]=opaque;return new(actor,owner,body.ToImmutableArray());}
    private static LocalDungeonBossConfirmationCommand Boss(byte opaque=0,ushort owner=1)=>Confirmation(403,owner,opaque);
    internal static LocalDungeonPlayResultCommand Play(byte opaque=0)
    {var body=new byte[53];body[10]=23;body[^1]=opaque;return new(23,body.ToImmutableArray());}
    private static async Task<LocalDungeonSettlementOutcome> Execute(Fixture f,SessionCommand command,ILocalAssetsStore? store=null,
        ILocalDungeonCardRewardCatalog? rewards=null,ILocalDungeonPaidCardRewardCatalog? paidRewards=null,
        ILocalDungeonSpecialRewardCatalog? specialRewards=null,TimeProvider? timeProvider=null,
        ILocalDungeonCompletionRewardCatalog? completionRewards=null,ILocalDungeonLuckPolicy? luck=null)
    {
        var executor=new LocalDungeonSettlementExecutor(f.Store,store??f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()),
            rewards,paidRewards,specialRewards,timeProvider,completionRewards:completionRewards,luck:luck);
        var effect=await executor.ExecuteAsync(command,f.Context,default);
        return (LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
    }
    private static async Task RestrictedRewards()
    {
        await using var f=await Seed("advancement-no-rewards");
        f.Run=f.Run with {Definition=f.Run.Definition! with {DisableExperience=true,DisableDrops=true,DisableClearReward=true,UsesOrdinaryRewards=false}};
        var free=new CardRewards();var paid=new PaidRewards();
        await Kill(f,402);await Kill(f,403);
        Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(0,free.Calls.Count);Check.Equal(0,paid.Calls.Count);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,(await Execute(f,Paid(),rewards:free,paidRewards:paid)).Result);
        Check.Equal(0L,f.Assets.Gold);
        await using var ordinary=await RewardFixture("advancement-forbidden-plan",new CardRewards());
        ordinary.Run=ordinary.Run with {Definition=ordinary.Run.Definition! with {UsesOrdinaryRewards=false}};
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(ordinary,Free())).Result);
    }
    private static async Task Storage()
    {
        await using var f=await Seed("exact");
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Boss())).Result);
        await Kill(f,403);Check.True(!f.Run.DungeonCleared);Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Boss())).Result);
        await Kill(f,402);Check.True(f.Run.DungeonCleared);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        long enteredRevision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss())).Result);Check.Equal(enteredRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long completedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(completedRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,new LocalDungeonFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,new LocalDungeonFreeCardCommand())).Result);
        Check.Equal(completedRevision,f.Account.Selected.Revision);Check.Equal(100UL,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal((byte)2,f.Account.Selected.Level);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var durable=await (await f.ColdStoreAsync()).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await (await f.ColdStoreAsync()).ReadAssetsAsync(durable,default);
        Check.Equal(4,assets.Receipts.Count);Check.Equal(completedRevision,durable.Selected!.Revision);Check.Equal(100UL,durable.Selected.Gameplay.Progression.Experience);
        var entry=assets.Receipts[LocalDungeonSettlementRules.EntryKey(f.Run)];var result=assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)];
        Check.True(entry.Revision>0 && result.Revision>entry.Revision);Check.True(entry.Grants.IsEmpty && result.Grants.IsEmpty);
        Check.Equal(0U,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)!.ClearExperienceAward);
        var original=f.Run;f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {RunId=Guid.NewGuid()};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {MonsterExperienceTotals=[0,0,0,80]};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
    }
    private static LocalDungeonRoom CleanupRoom()=>new(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,0),new(14,1,0)]);
    private static async Task CompanionSettlement()
    {
        // Synthetic multi-room spawn: companions share the actor range, but
        // never supply monster deaths, experience or card reward weight.
        var start=new LocalDungeonRoom(0,0,901,[new(11,1,0)]){Companions=[new(65006,20,5,0)]};
        var middle=new LocalDungeonRoom(1,0,902,[new(13,1,1)])
            {Companions=[new(65006,20,5,0),new(65007,20,5,1)]};
        var bossRoom=new LocalDungeonRoom(2,0,903,[new(12,1,3),new(14,1,0)])
            {Companions=[new(65006,20,5,0)]};
        await using var f=await Seed("companion-gaps",start);
        f.Run=f.Run with {ActorFirst=700,Definition=f.Run.Definition! with {BossX=2,Rooms=[bossRoom,middle,start]}};
        await Kill(f,700);
        f.Run=f.Run with {Room=LocalDungeonNavigation.Destination(f.Run,1,0),
            InitializedRooms=f.Run.InitializedRooms.Add((1,0))};
        Check.Equal((ushort)702,LocalDungeonNavigation.ActorBase(f.Run));await Kill(f,702);
        f.Run=f.Run with {Room=LocalDungeonNavigation.Destination(f.Run,2,0),
            InitializedRooms=f.Run.InitializedRooms.Add((2,0))};
        Check.Equal((ushort)705,LocalDungeonNavigation.ActorBase(f.Run));
        var confirm=Confirmation(705,f.Account.Selected!.Id);
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,confirm)).Result);
        await Kill(f,705);await Cleanup(f,706);Check.True(f.Run.DungeonCleared);
        Check.True(f.Run.MonsterExperienceTotals.SequenceEqual(new uint[]{20,40,0,80}));
        Check.True(f.Run.DeadActors.SetEquals(new ushort[]{700,702,705,706}));

        var cold=await f.ColdStoreAsync();
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        LocalDungeonSettlementRules.ValidateConfirmationDeaths(f.Account,f.Assets,f.Run);
        Check.Equal(7U,LocalDungeonSettlementRules.RewardWeight(f.Account,f.Assets,f.Run));
        foreach(ushort companion in new ushort[]{701,703,704,707})
            Check.Throws<InvalidDataException>(()=>LocalDungeonSettlementRules.ValidateConfirmationDeaths(
                f.Account,f.Assets,f.Run with {DeadActors=f.Run.DeadActors.Add(companion)}));
        var receipts=f.Assets.Receipts;
        await SaveReceipts(f,receipts.Remove(LocalDungeonCombatRules.DeathKey(f.Run,middle,702)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,confirm)).Result);
        await SaveReceipts(f,receipts);

        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,new LocalDungeonTryConfirmPendingCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
        var rewards=new CardRewards();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:rewards)).Result);
        Check.Equal((f.Run.RunId,7U),rewards.Calls.Single());
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free())).Result);
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(true))).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(37L,(await cold.ReadAssetsAsync(f.Account,default)).Gold);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }
    private static ILocalQuestCatalog CleanupQuests()
    {
        string text=LocalGameplayRulesTests.MeetNpc;
        return new LocalGameplayRulesTests.QuestCatalog(
            LocalQuestCatalog.Parse(100,text.Replace("meet npc","hunt monster",StringComparison.Ordinal).Replace("100\n[/int data]","3 -1 11 1\n[/int data]",StringComparison.Ordinal)),
            LocalQuestCatalog.Parse(101,text.Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","901\n[/int data]",StringComparison.Ordinal)),
            LocalQuestCatalog.Parse(102,text.Replace("meet npc","condition under clear",StringComparison.Ordinal).Replace("[sub type]\n-1","[sub type]\n6",StringComparison.Ordinal)
                .Replace("100\n[/int data]","3 -1\n[/int data]",StringComparison.Ordinal)));
    }
    private sealed class NoCleanupDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>throw new InvalidDataException("Unowned boss cleanup must not roll any ground reward");
    }
    private sealed class ConfirmationDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public List<ushort> Actors { get; }=[];
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Actors.Add(actor);return actor==402?[new(37)]:[];}
    }
    private static async Task Cleanup(Fixture f,ushort actor)
    {
        var effect=await Combat(f,Death(actor,ushort.MaxValue),drops:new NoCleanupDrops());
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected cleanup preparation");
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Drops.IsEmpty);Check.True(!outcome.LeveledUp);
    }
    private static void CombatRejected(CommandEffect effect,string boundary)
    {
        using var prepared=effect.Prepared;Check.True(prepared is null,boundary+" unexpectedly prepared a write");
        var outcome=(LocalDungeonCombatOutcome)effect.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);
    }
    private static async Task CombatNoOp(Fixture f,LocalDungeonDeathCommand report,string boundary)
    {
        var run=f.Run;var account=f.Account;var assets=f.Assets;
        var effect=await Combat(f,report);
        using var prepared=effect.Prepared;
        Check.True(prepared is null,boundary+" unexpectedly prepared a write");
        Check.True(effect.Outcome!.StateChanges.IsEmpty);
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)f.Apply(effect).Outcome!).Result);
        Check.True(ReferenceEquals(run,f.Run)&&ReferenceEquals(account,f.Account)&&ReferenceEquals(assets,f.Assets));
        var cold=await f.ColdStoreAsync();
        Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(account,default)));
    }
    private static async Task SaveReceipts(Fixture f,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        await using var db=await f.OpenSqlAsync();
        await ReceiptHistoryTestData.ReplaceAsync(db,f.Account.Selected!.Id,JsonSerializer.SerializeToUtf8Bytes(receipts));
    }
    private static async Task DummyBossCleanup()
    {
        await using var f=await Seed("dummy-apc-boss",new(0,0,901,[new(63821,50,3){Dummy=true},new(2005,50,3){AiScriptIndex=1}]));
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)(await Combat(f,Death(402,ushort.MaxValue))).Outcome!).Result);
        await Kill(f,403);Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);
        await Cleanup(f,402);Check.True(f.Run.DungeonCleared);
        var proof=LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402);
        Check.Equal((ushort)403,proof.CleanupBossActor);Check.Equal(0U,proof.ExperienceAward);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        await using var only=await Seed("dummy-no-real-boss",new(0,0,901,[new(107009972,100,3){Dummy=true}]));
        CombatRejected(await Combat(only,Death(402,ushort.MaxValue)),"A cinematic dummy needs its separate proven event source");
    }
    private static async Task BossCleanup()
    {
        await PendingConfirmationChecks();
        await using var f=await Seed("boss-cleanup",CleanupRoom(),20,CleanupQuests());await ObjectConfirmationChecks(f);await Kill(f,403);
        var character=f.Account.Selected!;long bossRevision=character.Revision;
        Check.Equal(100UL,character.Gameplay.Progression.Experience);Check.Equal((byte)2,character.Level);
        Check.Equal((ushort)11,character.Gameplay.Progression.Sp);
        var bossReceipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,403)];
        using(var input=JsonDocument.Parse(bossReceipt.Input))
        {Check.Equal("TrustedLocalClientCombat/v1",input.RootElement.GetProperty("Version").GetString()!);Check.True(!input.RootElement.TryGetProperty("CleanupBossActor",out _));}
        await Cleanup(f,402);await Cleanup(f,404);
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        Check.True(!f.Run.DungeonCleared);Check.True(!f.Run.ClearedRooms.Contains(((byte)0,(byte)0)));
        Check.True(!f.Run.DeadActors.Contains(405));Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[101].Remaining.Single());
        await Cleanup(f,405);Check.True(f.Run.DungeonCleared);Check.Equal(4,f.Run.DeadActors.Count);
        Check.Equal(bossRevision+3,f.Account.Selected!.Revision);
        Check.Equal(character.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);Check.Equal(character.Stats,f.Account.Selected.Stats);
        Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[100].Remaining.Single());
        Check.True(f.Account.Selected.Gameplay.Quests.Active[100].Receipts.IsEmpty);
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[101].Remaining.Single());
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[102].Remaining.Single());
        Check.True(f.Run.MonsterExperienceTotals.SequenceEqual(new uint[]{0,0,0,80}));
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(1,f.Run.NextGroundSlot);Check.Equal(0L,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        foreach(ushort actor in new ushort[]{402,404,405})
        {
            var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,actor)];
            using var input=JsonDocument.Parse(receipt.Input);
            Check.Equal("TrustedLocalClientBossCleanup/v1",input.RootElement.GetProperty("Version").GetString()!);
            Check.Equal((ushort)403,input.RootElement.GetProperty("CleanupBossActor").GetUInt16());
            Check.Bytes(Death(actor,ushort.MaxValue).CompleteBody.ToArray(),Convert.FromBase64String(input.RootElement.GetProperty("Body").GetString()!));
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
            Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);Check.True(receipt.Grants.IsEmpty);
        }
        long clearRevision=f.Account.Selected.Revision;var cleared=f.Run;
        var replay=await Combat(f,Death(405,ushort.MaxValue));Check.True(replay.Prepared is null);
        var replayOutcome=(LocalDungeonCombatOutcome)f.Apply(replay).Outcome!;Check.Equal(LocalDungeonCombatStatus.Replay,replayOutcome.Result);
        Check.Equal(clearRevision,f.Account.Selected.Revision);Check.True(ReferenceEquals(cleared,f.Run));
        CombatRejected(await Combat(f,Death(405,ushort.MaxValue,1)),"Changed complete cleanup tail");
        // A new repository reads actual committed facts. The live run is retained
        // only to verify settlement proof; reconnect itself does not restore it.
        var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);Check.Equal(4,f.Assets.Receipts.Count);
        var all=f.Assets.Receipts;string finalKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,405);
        await SaveReceipts(f,all.Remove(finalKey));Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        Check.Equal(clearRevision,f.Account.Selected!.Revision);Check.True(f.Settlement is null);
        await SaveReceipts(f,all);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long settledRevision=f.Account.Selected.Revision;
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(6,f.Assets.Receipts.Count);Check.Equal(100UL,f.Account.Selected!.Gameplay.Progression.Experience);
        var settled=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result)!;
        Check.True(settled.MonsterExperienceTotals.SequenceEqual(new uint[]{0,0,0,80}));Check.Equal(0U,settled.ClearExperienceAward);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(settledRevision,f.Account.Selected.Revision);
        await cold.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(100UL,f.Account.Characters.Single().Gameplay.Progression.Experience);f.Run=LocalDungeonState.Empty;
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Boss())).Result);
    }
    private static async Task PendingConfirmationChecks()
    {
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,3)]);
        await using var f=await Seed("pending-two-bosses",room,quests:CleanupQuests());ushort owner=f.Account.Selected!.Id;
        var first=Confirmation(403,owner,77);var second=Confirmation(404,owner,88);
        await Sql(f,"CREATE TRIGGER pending_confirmation_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pending confirmation is read-only'");
        try
        {
            await ReadOnly(first,LocalDungeonSettlementStatus.PendingConfirmation);
            Check.True(f.Pending.Current(f.Account,f.Run));Check.Equal(1,f.Pending.Confirmations.Length);
            Check.Equal((ushort)403,f.Pending.Confirmations[0].Actor);Check.Bytes(first.CompleteBody.ToArray(),f.Pending.Confirmations[0].CompleteBody.ToArray());
            var one=f.Pending;
            await ReadOnly(first,LocalDungeonSettlementStatus.PendingConfirmation);Check.True(ReferenceEquals(one,f.Pending));
            await ReadOnly(first with {CompleteBody=first.CompleteBody.SetItem(38,78)},LocalDungeonSettlementStatus.Rejected);Check.True(ReferenceEquals(one,f.Pending));
            await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.ConfirmationSkipped);Check.True(ReferenceEquals(one,f.Pending));
            await ReadOnly(second,LocalDungeonSettlementStatus.PendingConfirmation);
            Check.True(f.Pending.Confirmations.Select(p=>p.Actor).SequenceEqual(new ushort[]{403,404}));
            Check.Bytes(second.CompleteBody.ToArray(),f.Pending.Confirmations[1].CompleteBody.ToArray());
            var two=f.Pending;
            await ReadOnly(Confirmation(405,owner),LocalDungeonSettlementStatus.Rejected);Check.True(ReferenceEquals(two,f.Pending));
            await ReadOnly(Confirmation(402,owner),LocalDungeonSettlementStatus.ObjectConfirmed);Check.True(ReferenceEquals(two,f.Pending));
            f.Pending=two with {Confirmations=two.Confirmations.Add(new(first.Actor,first.CompleteBody))};
            await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.Rejected);f.Pending=two;
            foreach(var stale in new[]{two with {Owner=Guid.NewGuid()},two with {Epoch=two.Epoch+1},two with {CharacterId=checked((ushort)(owner+1))}})
            {
                f.Pending=stale;await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.ConfirmationSkipped);
                Check.Equal(LocalDungeonPendingConfirmationState.Empty,f.Pending);
            }
            f.Pending=two;
            var current=f.Run;
            var other=new LocalDungeonRoom(1,0,902,[new(14,1,3)]);
            foreach(var stale in new[]{current with {RunId=Guid.NewGuid()},current with {DeathCycle=current.DeathCycle+1},
                current with {Definition=current.Definition! with {ResourceHash=new('E',64)}},
                current with {Definition=current.Definition! with {Rooms=[room,other]},Room=other,InitializedRooms=current.InitializedRooms.Add((1,0))}})
            {
                f.Run=stale;await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.ConfirmationSkipped);
                Check.Equal(LocalDungeonPendingConfirmationState.Empty,f.Pending);f.Pending=two;
            }
            f.Run=current;
        }
        finally{await Sql(f,"DROP TRIGGER pending_confirmation_no_write");}
        var pending=f.Pending;long revision=f.Account.Selected.Revision;
        await Kill(f,403);Check.True(!f.Run.DungeonCleared);Check.True(ReferenceEquals(pending,f.Pending));
        await Kill(f,404);Check.True(!f.Run.DungeonCleared);Check.True(ReferenceEquals(pending,f.Pending));
        await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.ConfirmationSkipped);
        await Kill(f,402);Check.True(f.Run.DungeonCleared);Check.Equal(revision+3,f.Account.Selected.Revision);
        Check.True(f.Run.MonsterExperienceTotals.SequenceEqual(new uint[]{20,0,0,160}));
        Check.Equal(180UL,f.Account.Selected.Gameplay.Progression.Experience);Check.True(f.Settlement is null);
        Check.Equal(3,f.Assets.Receipts.Count);Check.True(ReferenceEquals(pending,f.Pending));
        // A late ordinary report consumes its committed death without deciding
        // settlement. A fabricated or missing permanent receipt still fails.
        await ReadOnly(Confirmation(402,owner),LocalDungeonSettlementStatus.ObjectConfirmed);
        var receipts=f.Assets.Receipts;string normalKey=LocalDungeonCombatRules.DeathKey(f.Run,room,402);
        await SaveReceipts(f,receipts.Remove(normalKey));await ReadOnly(Confirmation(402,owner),LocalDungeonSettlementStatus.Rejected);
        var normalInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipts[normalKey].Input)!;
        await SaveReceipts(f,receipts.SetItem(normalKey,receipts[normalKey] with {Input=JsonSerializer.Serialize(normalInput with {Version="SyntheticForgedOrdinary"})}));
        await ReadOnly(Confirmation(402,owner),LocalDungeonSettlementStatus.Rejected);
        await SaveReceipts(f,receipts);
        var before=f.Account;var beforeRun=f.Run;var beforeAssets=f.Assets;string saved=await ConfirmationFacts(f);
        await Sql(f,"CREATE TRIGGER pending_entry_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-settlement%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pending entry rollback'; END IF; END");
        try
        {
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,new LocalDungeonTryConfirmPendingCommand())).Result);
            Check.True(ReferenceEquals(before,f.Account)&&ReferenceEquals(beforeRun,f.Run)&&ReferenceEquals(beforeAssets,f.Assets)&&ReferenceEquals(pending,f.Pending));
            Check.True(f.Settlement is null);Check.Equal(saved,await ConfirmationFacts(f));
            var replay=await Combat(f,Death(402,owner));Check.True(replay.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(replay).Outcome!).Result);
            Check.True(ReferenceEquals(pending,f.Pending));Check.Equal(saved,await ConfirmationFacts(f));
        }
        finally{await Sql(f,"DROP TRIGGER pending_entry_rollback");}
        var entered=await Execute(f,new LocalDungeonTryConfirmPendingCommand());Check.Equal(LocalDungeonSettlementStatus.Entered,entered.Result);
        Check.Equal((ushort)403,entered.ConfirmationActor);Check.Equal(LocalDungeonPendingConfirmationState.Empty,f.Pending);
        Check.Equal(before.Selected!.Revision+1,f.Account.Selected.Revision);Check.Equal(180UL,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(4,f.Assets.Receipts.Count);Check.Equal((ushort)403,f.Settlement!.BossActor);
        var entry=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(f.Assets.Receipts[LocalDungeonSettlementRules.EntryKey(f.Run)].Input)!;
        Check.Bytes(first.CompleteBody.ToArray(),Convert.FromBase64String(entry.Body));
        await ReadOnly(new LocalDungeonTryConfirmPendingCommand(),LocalDungeonSettlementStatus.ConfirmationSkipped);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,first)).Result);
        Check.Equal(before.Selected.Revision+1,f.Account.Selected.Revision);
        var cold=await f.ColdStoreAsync();var durable=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(durable,default);
        Check.Equal(f.Account.Selected.Revision,durable.Selected!.Revision);Check.Equal(180UL,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(4,assets.Receipts.Count);Check.Equal(JsonSerializer.Serialize(f.Assets.Receipts),JsonSerializer.Serialize(assets.Receipts));
        async Task ReadOnly(SessionCommand command,LocalDungeonSettlementStatus expected)
        {
            var beforeReadAccount=f.Account;var beforeReadRun=f.Run;var beforeReadAssets=f.Assets;var beforeReadSettlement=f.Settlement;string facts=await ConfirmationFacts(f);
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
            var effect=await executor.ExecuteAsync(command,f.Context,default);Check.True(effect.Prepared is null);
            var outcome=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;Check.Equal(expected,outcome.Result);
            Check.True(outcome.StateChanges.All(s=>s is LocalDungeonPendingConfirmationState));
            Check.True(ReferenceEquals(beforeReadAccount,f.Account)&&ReferenceEquals(beforeReadRun,f.Run)&&ReferenceEquals(beforeReadAssets,f.Assets)&&ReferenceEquals(beforeReadSettlement,f.Settlement));
            Check.Equal(facts,await ConfirmationFacts(f));
            if(command is LocalDungeonBossConfirmationCommand report&&expected is LocalDungeonSettlementStatus.PendingConfirmation or LocalDungeonSettlementStatus.ObjectConfirmed)
                Check.Equal(report.Actor,outcome.ConfirmationActor);
        }
    }
    private static async Task ObjectConfirmationChecks(Fixture f)
    {
        var account=f.Account;var run=f.Run;var assets=f.Assets;var settlement=f.Settlement;
        string saved=await ConfirmationFacts(f);ushort owner=account.Selected!.Id;
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
        await Sql(f,"CREATE TRIGGER object_confirmation_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='object confirmation is read-only'");
        try
        {
            foreach(byte opaque in new byte[]{0,0,77})
                await CheckRequest(Confirmation(402,owner,opaque),LocalDungeonSettlementStatus.ObjectConfirmed);
            var ordinary=Confirmation(402,owner);
            foreach(var rejected in new[]{Confirmation(999,owner),Confirmation(402,0),Confirmation(402,ushort.MaxValue),
                ordinary with {Actor=404},Confirmation(402,checked((ushort)(owner+1))) with {ReportedOwnerKey=owner},
                ordinary with {CompleteBody=ordinary.CompleteBody.SetItem(4,1)},ordinary with {CompleteBody=ordinary.CompleteBody.SetItem(12,1)}})
                await CheckRequest(rejected,LocalDungeonSettlementStatus.Rejected);
            var other=new LocalDungeonRoom(1,0,902,[new(15,1,0)]);
            foreach(var boundary in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
                run with {Death=new(450,234,402,Stopwatch.GetTimestamp(),"synthetic")},run with {DeadActors=run.DeadActors.Add(402)},
                run with {Definition=run.Definition! with {Rooms=[run.Room!,other]},Room=other,InitializedRooms=run.InitializedRooms.Add((1,0))}})
            {
                f.Run=boundary;await CheckRequest(ordinary,LocalDungeonSettlementStatus.Rejected);
            }
            f.Run=run;
            var dead=account.Selected with {Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}};
            f.Account=account with {Selected=dead,Characters=[dead]};await CheckRequest(ordinary,LocalDungeonSettlementStatus.Rejected);f.Account=account;
            var foreign=await executor.ExecuteAsync(ordinary,f.Context with {SessionId=Guid.NewGuid()},default);
            using(foreign.Prepared){Check.True(foreign.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)foreign.Outcome!).Result);Check.True(foreign.Outcome.StateChanges.IsEmpty);}
            Check.Equal(saved,await ConfirmationFacts(f));
        }
        finally{f.Account=account;f.Run=run;await Sql(f,"DROP TRIGGER object_confirmation_no_write");}
        Check.True(LocalItemRules.SameAssets(assets,f.Assets));Check.True(ReferenceEquals(settlement,f.Settlement));
        Check.True(run.DeadActors.IsEmpty&&run.GroundDrops.IsEmpty&&!run.DungeonCleared);Check.Equal(20UL,account.Selected.Gameplay.Progression.Experience);
        Check.True(account.Selected.Gameplay.Quests.Active.Values.All(q=>q.Remaining.Single()==1&&q.Receipts.IsEmpty));
        async Task CheckRequest(LocalDungeonBossConfirmationCommand request,LocalDungeonSettlementStatus expected)
        {
            var beforeAccount=f.Account;var beforeRun=f.Run;var effect=await executor.ExecuteAsync(request,f.Context,default);
            using(effect.Prepared)
            {
                Check.True(effect.Prepared is null);var outcome=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
                Check.Equal(expected,outcome.Result);Check.True(!outcome.Apply);
                if(expected==LocalDungeonSettlementStatus.ObjectConfirmed)ReadOnlyAssetPublication(outcome,f.Account,assets);
                else Check.True(outcome.StateChanges.IsEmpty);
                if(expected==LocalDungeonSettlementStatus.ObjectConfirmed)Check.Equal(request.Actor,outcome.ConfirmationActor);
                Check.True(ReferenceEquals(beforeAccount,f.Account)&&ReferenceEquals(beforeRun,f.Run)&&LocalItemRules.SameAssets(assets,f.Assets)&&ReferenceEquals(settlement,f.Settlement));
                Check.Equal(saved,await ConfirmationFacts(f));
            }
        }
    }
    private static async Task<string> ConfirmationFacts(Fixture f)
    {
        await using var db=await f.OpenSqlAsync();
        using var command=db.CreateCommand();command.CommandText="SELECT * FROM local_entry_accounts ORDER BY account; SELECT * FROM local_entry_characters ORDER BY id; SELECT * FROM local_item_assets ORDER BY instance_id";
        await using var reader=await command.ExecuteReaderAsync();var tables=new List<List<object[]>>();
        do
        {
            var rows=new List<object[]>();
            while(await reader.ReadAsync()){var row=new object[reader.FieldCount];reader.GetValues(row);rows.Add(row);}
            tables.Add(rows);
        }while(await reader.NextResultAsync());
        return JsonSerializer.Serialize(tables);
    }
    private static async Task BossCleanupFailures()
    {
        await using var f=await Seed("boss-cleanup-fail",CleanupRoom(),quests:CleanupQuests());var original=f.Run;
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)(await Combat(f,Death(402,ushort.MaxValue))).Outcome!).Result);
        f.Run=original with {DeadActors=ImmutableHashSet.Create((ushort)403)};
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Memory boss marker without a permanent receipt");f.Run=original;
        await Kill(f,403);var run=f.Run;var account=f.Account;var selected=account.Selected!;long revision=selected.Revision;
        var dead=selected with {Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {Hp=0}}};
        foreach(var boundary in new (string Name,LocalDungeonState Run,LocalAccountSnapshot Account,LocalDungeonDeathCommand Report,bool Enabled)[]{
            ("Delegation disabled",run,account,Death(402,ushort.MaxValue),false),
            ("Unbound ordinary room script removal",run with {Definition=run.Definition! with {BossX=1}},account,UnattributedReport(402,7),true),
            ("Loading",run with {Phase=LocalDungeonPhase.Loading},account,Death(402,ushort.MaxValue),true),
            ("Unloaded",run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},account,Death(402,ushort.MaxValue),true),
            ("Dead player",run,account with {Selected=dead,Characters=[dead]},Death(402,ushort.MaxValue),true),
            ("Wrong owner run",run with {Owner=Guid.NewGuid()},account,Death(402,ushort.MaxValue),true),
            ("Old epoch",run with {Epoch=run.Epoch+1},account,Death(402,ushort.MaxValue),true),
            ("Wrong run",run with {RunId=Guid.NewGuid()},account,Death(402,ushort.MaxValue),true),
            ("Unknown actor",run,account,Death(999,ushort.MaxValue),true),
            ("Wrong owner",run,account,Death(402,checked((ushort)(selected.Id+1))),true),
            ("Absent owner zero",run,account,Death(402,0),true),
            ("Unowned rows",run,account,Death(402,ushort.MaxValue,rows:1),true),
            ("Unowned boss",run,account,Death(403,ushort.MaxValue),true)})
        {
            f.Run=boundary.Run;f.Account=boundary.Account;
            CombatRejected(await Combat(f,boundary.Report,boundary.Enabled),boundary.Name);
            Check.Equal(revision,f.Account.Selected!.Revision);
        }
        f.Run=run;f.Account=account;string bossKey=LocalDungeonCombatRules.DeathKey(run,run.Room!,403);var receipts=f.Assets.Receipts;
        await SaveReceipts(f,receipts.Remove(bossKey));CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Missing durable boss receipt");
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipts[bossKey].Input)!;
        await SaveReceipts(f,receipts.SetItem(bossKey,receipts[bossKey] with {Input=JsonSerializer.Serialize(input with {Version="SyntheticForgedBoss"})}));
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Forged durable boss source");await SaveReceipts(f,receipts);
        await Cleanup(f,402);await Cleanup(f,404);var before=f.Run;var beforeCharacter=f.Account.Selected!;
        await Sql(f,"CREATE TRIGGER boss_cleanup_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%TrustedLocalClientBossCleanup/v1%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic cleanup rollback'; END IF; END");
        CombatRejected(await Combat(f,Death(405,ushort.MaxValue)),"Actual SQL clear rollback");
        Check.True(ReferenceEquals(before,f.Run));Check.True(!f.Run.DeadActors.Contains(405));Check.True(!f.Run.DungeonCleared);
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(saved,default);Check.Equal(beforeCharacter.Revision,saved.Selected!.Revision);
        Check.True(LocalItemRules.SameProfile(beforeCharacter.Gameplay,saved.Selected.Gameplay));Check.Equal(3,assets.Receipts.Count);
        Check.True(!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,405)));
        Check.Equal(LocalDungeonSettlementStatus.PendingConfirmation,(await Execute(f,Boss())).Result);
        await Sql(f,"DROP TRIGGER boss_cleanup_fail");await Cleanup(f,405);
        // Settlement validates the final cleanup and its boss dependency from
        // the database even when the owner's in-memory clear flag is already set.
        receipts=f.Assets.Receipts;await SaveReceipts(f,receipts.Remove(bossKey));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);Check.True(f.Settlement is null);
        await SaveReceipts(f,receipts);Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        await using var multiple=await Seed("boss-cleanup-multiple",CleanupRoom() with
            {Monsters=[new(11,1,0),new(12,1,3),new(13,1,0),new(14,1,3)]});
        await Kill(multiple,403);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)(await Combat(multiple,Death(402,ushort.MaxValue))).Outcome!).Result);
        await Kill(multiple,405);multiple.Run=multiple.Run with {NextGroundSlot=ushort.MaxValue+1};
        await Cleanup(multiple,402);await Cleanup(multiple,404);Check.True(multiple.Run.DungeonCleared);
        Check.Equal(ushort.MaxValue+1,multiple.Run.NextGroundSlot);Check.True(multiple.Run.GroundDrops.IsEmpty);
        await using var unknown=await Seed("boss-cleanup-unknown",CleanupRoom());await Kill(unknown,403);
        await Cleanup(unknown,402);await Cleanup(unknown,404);var uninstalled=unknown.Run;
        var cause=new IOException("Synthetic cleanup post-COMMIT result lost");
        var executor=new LocalDungeonCombatExecutor(new UnknownStore(unknown.Store,cause),unknown.Quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
        var pending=await executor.ExecuteAsync(Death(405,ushort.MaxValue),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown cleanup COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.True(ReferenceEquals(uninstalled,unknown.Run));Check.True(!unknown.Run.DungeonCleared);
        cold=await unknown.ColdStoreAsync();saved=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        assets=await cold.ReadAssetsAsync(saved,default);Check.Equal(unknown.Account.Selected!.Revision+1,saved.Selected!.Revision);
        Check.Equal(80UL,saved.Selected.Gameplay.Progression.Experience);Check.Equal(4,assets.Receipts.Count);
        Check.True(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(assets.Receipts[LocalDungeonCombatRules.DeathKey(unknown.Run,unknown.Run.Room!,405)].Result)!.DungeonCleared);
        unknown.Account=saved;unknown.Assets=assets;unknown.Run=LocalDungeonState.Empty;
        CombatRejected(await Combat(unknown,Death(405,ushort.MaxValue)),"Committed cleanup cannot restore an inactive run");
    }
    private sealed record SyntheticBootstrapCommand : SessionCommand;
    private sealed record SyntheticRetryBootstrapCommand : SessionCommand;
    private sealed record SyntheticBootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run,new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=1}];}
    private sealed record SyntheticRetryBootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run,Fixture.Settlement!,
            new LocalDungeonActorSpace(Fixture.Account.OwnerGuid,404)];
    }
    private sealed class SyntheticBootstrapExecutor : ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command switch
            {
                SyntheticBootstrapCommand=>ValueTask.FromResult(new CommandEffect("SyntheticBossCleanupBootstrap",new SyntheticBootstrapOutcome(Fixture))),
                SyntheticRetryBootstrapCommand=>ValueTask.FromResult(new CommandEffect("SyntheticRetryBootstrap",new SyntheticRetryBootstrapOutcome(Fixture))),
                _=>Inner.ExecuteAsync(command,context,token)
            };
    }
    private static async Task RetryTcp(byte option)
    {
        // The settled run and consumed402/403 actor range are synthetic setup.
        // Retry, its replay and new selection/entry/load use real TCP routes and MySQL.
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("exit-tcp-"+option,owner:owner.Id,token:deadline.Token);
        byte destination=option==0?(byte)3:(byte)99;
        long fatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow);
        var current=f.Account.Selected!;
        current=current with {Gameplay=current.Gameplay with {Progression=current.Gameplay.Progression with
            {FatigueDay=fatigueDay}}};
        // Town-position saves retain the durable gameplay profile. Set this
        // fixture's day through the shared gameplay write and verify it cold.
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,current,f.Assets,deadline.Token))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var fixtureStore=await f.ColdStoreAsync();
        var fixtureAccount=await fixtureStore.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
        Check.Equal(fatigueDay,fixtureAccount.Selected!.Gameplay.Progression.FatigueDay);
        Check.Equal((ushort)144,fixtureAccount.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(f.Account.Selected!.Revision,fixtureAccount.Selected.Revision);
        f.Account=fixtureAccount;f.Assets=await fixtureStore.ReadAssetsAsync(f.Account,deadline.Token);
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss());await Execute(f,Play());
        if(option==1)await Execute(f,new LocalDungeonCardLayoutCommand());
        var completed=f.Run;var before=f.Account.Selected!;var beforeAssets=f.Assets;
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes()));
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(completed.Definition!),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),f.Store)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticRetryBootstrapCommand(),deadline.Token);
            await Retry(1);
            var returned=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(before.Revision+1,returned.Selected!.Revision);
            Check.Equal(before.Gameplay.Progression.Fatigue,returned.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(before.Gameplay.Progression.Experience,returned.Selected.Gameplay.Progression.Experience);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(returned)!=true);
            Check.Equal((byte?)option,owner.Snapshot.Get<LocalDungeonSettlementState>()!.ExitOption);
            Check.Equal(404,owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
            // A duplicate must still project teardown but cannot issue a second write.
            await Sql(f,"CREATE TRIGGER tcp_retry_duplicate_must_not_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='retry duplicate must be read-only'");
            await Retry(2);Check.Equal(returned,owner.Snapshot.Get<LocalAccountSnapshot>()!);
            // Incident order: after the committed exit, the retired window
            // queues more option previews before the real selector/entry pair.
            // Refuse those previews without disconnecting or saving again.
            foreach(byte preview in new byte[]{2,0,1,0})
            {
                ushort sequence=checked((ushort)(30+preview));
                await LocalEntryTests.Send(client,72,[2,preview,1],sequence);
                Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);
            }
            await LocalEntryTests.Send(client,120,[],39);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,39)).Body);
            Check.True(ReferenceEquals(returned,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal((byte?)option,owner.Snapshot.Get<LocalDungeonSettlementState>()!.ExitOption);
            await Sql(f,"DROP TRIGGER tcp_retry_duplicate_must_not_save");
            await LocalEntryTests.Send(client,15,option==0?[255,255,255,255]:[destination,0,0,0],3);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,15,3)).Body);
            foreach(ushort opcode in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(client,0,opcode,3);
            // Real15/16 retain their destination; next-task may name another dungeon.
            byte[] body=[destination,0,0,0,0,0,0,0,0,255,255,0,0,0,0,0,0,0,0,0,0];
            await LocalEntryTests.Send(client,16,body,4);
            foreach(var (cls,opcode) in new (byte,ushort)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
            {
                var packet=await LocalEntryTests.ReadExpected(client,cls,opcode,4);
                if(cls==1)Check.Bytes([1,3,(byte)before.Id,(byte)(before.Id>>8)],packet.Body);
                if(opcode==29)
                {
                    Check.Equal((byte)2,packet.Body[18]);
                    Check.Equal((ushort)404,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(25)));
                    Check.Equal((ushort)405,BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(46)));
                }
            }
            var fresh=owner.Snapshot.Get<LocalDungeonState>()!;var entered=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(completed.RunId!=fresh.RunId);Check.Equal(LocalDungeonPhase.Loading,fresh.Phase);
            Check.Equal((uint)destination,fresh.Definition!.Id);Check.Equal((ushort)404,fresh.ActorFirst);
            Check.Equal(406,owner.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor);
            Check.Equal(returned.Selected.Revision+1,entered.Selected!.Revision);
            Check.Equal((ushort)(before.Gameplay.Progression.Fatigue-1),entered.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(LocalDungeonSettlementState.Empty,owner.Snapshot.Get<LocalDungeonSettlementState>()!);
            await LocalEntryTests.Send(client,16,body,5);
            await LocalEntryTests.ReadExpected(client,1,16,5);Check.Equal(entered,owner.Snapshot.Get<LocalAccountSnapshot>()!);
            await LocalEntryTests.Send(client,37,new byte[8],6);
            foreach(var (cls,opcode) in new (byte,ushort)[]{(1,37),(0,37),(0,30),(0,120),(0,36),(0,3)})
                await LocalEntryTests.ReadExpected(client,cls,opcode,6);
            Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            var loaded=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(entered.Selected.Revision+1,loaded.Revision);
            var durable=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            var assets=await f.Store.ReadAssetsAsync(durable,deadline.Token);
            Check.Equal(loaded.Revision,durable.Selected!.Revision);
            var checkpoint=durable.Selected.Gameplay.DungeonCheckpoint;
            Check.True(checkpoint is not null,"C37 must durably save the ordinary dungeon checkpoint");
            Check.Equal(loaded.Gameplay.DungeonCheckpoint,checkpoint);
            using var checkpointJson=JsonDocument.Parse(checkpoint!.RunJson);
            Check.Equal((int)LocalDungeonPhase.Ready,checkpointJson.RootElement.GetProperty(nameof(LocalDungeonState.Phase)).GetInt32());
            Check.Equal(entered.Selected.Gameplay.Progression.Fatigue,durable.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(beforeAssets.Gold,assets.Gold);Check.Equal(beforeAssets.Coin,assets.Coin);Check.Equal(beforeAssets.Cera,assets.Cera);
            Check.Equal(JsonSerializer.Serialize(beforeAssets.Receipts),JsonSerializer.Serialize(assets.Receipts));
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
            Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            await f.CheckStoppedServerStorageAsync();
        }
        async Task Retry(ushort sequence)
        {
            await LocalEntryTests.Send(client,72,[1,option,1],sequence);
            if(option==1)await LocalEntryTests.Send(client,72,[1,3,1],(ushort)(sequence+10));
            if(option==0)Check.Bytes(Convert.FromHexString("0C009C00000000000000"),(await LocalEntryTests.ReadExpected(client,0,36,sequence)).Body);
            Check.Bytes([1,1,option],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);
            var area=(await LocalEntryTests.ReadExpected(client,0,23,sequence)).Body;
            Check.Equal(13,area.Length);Check.Equal(before.Id,BinaryPrimitives.ReadUInt16LittleEndian(area));
            Check.Equal((uint)before.Town,BinaryPrimitives.ReadUInt32LittleEndian(area.AsSpan(2)));Check.Equal((byte)before.Area,area[6]);
            var town=Convert.FromHexString("260101000000C201EA000500");BinaryPrimitives.WriteUInt16LittleEndian(town.AsSpan(4),before.Id);
            Check.Bytes(town,(await LocalEntryTests.ReadExpected(client,0,24,sequence)).Body);
            if(option==1)
            {
                // Ordered heartbeat proves outer3 produced no overriding ACK or teardown.
                await LocalEntryTests.Send(client,120,[],(ushort)(sequence+20));
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,(ushort)(sequence+20))).Body);
            }
        }
    }
    private static async Task BossCleanupTcp()
    {
        // Only the loaded-room setup is synthetic. C39/C117/C46/C72/C35 use the real
        // Host routes, owner queue and MySQL writes over a dynamic loopback port.
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("boss-cleanup-tcp",CleanupRoom(),20,owner:owner.Id,token:deadline.Token);
        var quests=new LocalGameplayRulesTests.QuestCatalog();var drops=new ConfirmationDrops();
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests)),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true,drops)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            ushort sequence=1,player=f.Account.Selected!.Id;
            var beforeConfirmation=owner.Snapshot;string saved=await ConfirmationFacts(f);
            await Sql(f,"CREATE TRIGGER tcp_confirmation_no_write BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='object confirmation is read-only'");
            try
            {
                await LocalEntryTests.Send(client,117,Confirmation(402,player).CompleteBody.ToArray(),sequence);
                Check.Bytes([1,0,146,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);sequence++;
                await ConfirmationBarrier();
                foreach(var request in new[]{Confirmation(999,player),Confirmation(402,0),Confirmation(402,ushort.MaxValue)})
                {
                    await LocalEntryTests.Send(client,117,request.CompleteBody.ToArray(),sequence);
                    Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);sequence++;
                    await ConfirmationBarrier();
                }
            }
            finally{await Sql(f,"DROP TRIGGER tcp_confirmation_no_write");}
            await LocalEntryTests.Send(client,39,Death(402,player).CompleteBody.ToArray(),sequence);
            var expectedDrop=new byte[135];BinaryPrimitives.WriteUInt16LittleEndian(expectedDrop,402);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedDrop.AsSpan(2),1);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedDrop.AsSpan(4),0x01920001);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedDrop.AsSpan(8),1);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedDrop.AsSpan(14),37);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedDrop.AsSpan(127),ushort.MaxValue);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedDrop.AsSpan(129),player);expectedDrop[133]=255;
            Check.Bytes(expectedDrop,(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            var ordinaryExperience=new byte[91];Convert.FromHexString("012800000000000000000000000700070003000300").CopyTo(ordinaryExperience,0);
            Check.Bytes(ordinaryExperience,(await LocalEntryTests.ReadExpected(client,0,37,sequence)).Body);sequence++;
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(402));
            Check.Equal(40UL,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Experience);
            Check.Equal(1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
            // Early Boss117 acknowledges the object without inventing a death,
            // clear or formal settlement. A real120 reply proves no31 was sent.
            var beforePending=owner.Snapshot;string pendingSaved=await ConfirmationFacts(f);
            await LocalEntryTests.Send(client,117,Boss(owner:player).CompleteBody.ToArray(),sequence);
            Check.Bytes([1,0,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,120,[],sequence);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
            Check.Equal(pendingSaved,await ConfirmationFacts(f));
            foreach(Type state in new[]{typeof(LocalAccountSnapshot),typeof(LocalAssetsSnapshot),typeof(LocalDungeonState),typeof(LocalDungeonSettlementState)})
                Check.True(ReferenceEquals(beforePending.Modules!.GetValueOrDefault(state),owner.Snapshot.Modules!.GetValueOrDefault(state)));
            Check.Equal((ushort)403,owner.Snapshot.Get<LocalDungeonPendingConfirmationState>()!.Confirmations.Single().Actor);
            await LocalEntryTests.Send(client,39,Death(403,player).CompleteBody.ToArray(),sequence);
            Check.Bytes([147,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            var expectedExperience=new byte[91];expectedExperience[0]=2;
            BinaryPrimitives.WriteUInt64LittleEndian(expectedExperience.AsSpan(1),120);
            foreach(int offset in new[]{13,15})BinaryPrimitives.WriteUInt16LittleEndian(expectedExperience.AsSpan(offset),11);
            foreach(int offset in new[]{17,19})BinaryPrimitives.WriteUInt16LittleEndian(expectedExperience.AsSpan(offset),3);
            Check.Bytes(expectedExperience,(await LocalEntryTests.ReadExpected(client,0,37,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,39,Death(404,ushort.MaxValue).CompleteBody.ToArray(),sequence);
            Check.Bytes([148,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);sequence++;
            var beforeFinal=owner.Snapshot;var awaiting=beforeFinal.Get<LocalDungeonPendingConfirmationState>()!;
            var finalDeath=Death(405,ushort.MaxValue).CompleteBody.ToArray();
            await Sql(f,"CREATE TRIGGER tcp_entry_rollback BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-settlement:v1:%:entry%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='pending entry only rollback'; END IF; END");
            try
            {
                await LocalEntryTests.Send(client,39,finalDeath,sequence);
                Check.Bytes([149,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);sequence++;
                await LocalEntryTests.Send(client,120,[],sequence);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
                Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
                var committedRun=owner.Snapshot.Get<LocalDungeonState>()!;
                var committedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                Check.True(committedRun.DungeonCleared);Check.Equal(4,committedRun.DeadActors.Count);
                Check.True(ReferenceEquals(awaiting,owner.Snapshot.Get<LocalDungeonPendingConfirmationState>()));
                Check.True(awaiting.Current(committedAccount,committedRun));Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>() is null);
                Check.Equal(beforeFinal.Get<LocalAccountSnapshot>()!.Selected!.Revision+1,committedAccount.Selected!.Revision);
                Check.Equal(120UL,committedAccount.Selected.Gameplay.Progression.Experience);
                var confirmedStore=await f.ColdStoreAsync();var confirmedAccount=await confirmedStore.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
                var confirmedAssets=await confirmedStore.ReadAssetsAsync(confirmedAccount,deadline.Token);
                Check.Equal(committedAccount.Selected.Revision,confirmedAccount.Selected!.Revision);Check.Equal(4,confirmedAssets.Receipts.Count);
                Check.True(!confirmedAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(committedRun)));
                var finalReceipt=LocalDungeonCombatRules.ReadCommittedDeath(confirmedAccount,confirmedAssets,committedRun,committedRun.Room!,405);
                Check.True(finalReceipt.DungeonCleared);Check.Equal(0U,finalReceipt.ExperienceAward);Check.True(finalReceipt.Drops.IsEmpty);
                var gold=LocalDungeonCombatRules.ReadCommittedDeath(confirmedAccount,confirmedAssets,committedRun,committedRun.Room!,402).Drops.Single();
                Check.Equal(0x01920001U,gold.ObjectKey);Check.Equal(37U,gold.Reward.Gold);
                Check.Equal(gold,committedRun.GroundDrops.Values.Single());Check.Equal(0L,confirmedAssets.Gold);
                Check.True(drops.Actors.SequenceEqual(new ushort[]{402,403}));
            }
            finally{await Sql(f,"DROP TRIGGER tcp_entry_rollback");}
            var clearBeforeReplay=owner.Snapshot;var committedAssets=clearBeforeReplay.Get<LocalAssetsSnapshot>()!;
            await LocalEntryTests.Send(client,39,finalDeath,sequence);
            Check.Bytes([149,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
            Check.Bytes([1,1,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,sequence)).Body);sequence++;
            Check.True(ReferenceEquals(clearBeforeReplay.Get<LocalDungeonState>(),owner.Snapshot.Get<LocalDungeonState>()));
            Check.Equal(clearBeforeReplay.Get<LocalAccountSnapshot>()!.Selected!.Revision+1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            var enteredAssets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(5,enteredAssets.Receipts.Count);
            foreach(var receipt in committedAssets.Receipts)
                Check.Equal(JsonSerializer.Serialize(receipt.Value),JsonSerializer.Serialize(enteredAssets.Receipts[receipt.Key]));
            Check.Equal(1,enteredAssets.Receipts.Keys.Count(key=>key==LocalDungeonSettlementRules.EntryKey(owner.Snapshot.Get<LocalDungeonState>()!)));
            Check.True(drops.Actors.SequenceEqual(new ushort[]{402,403}));Check.Equal(0L,enteredAssets.Gold);
            Check.Equal(LocalDungeonPendingConfirmationState.Empty,owner.Snapshot.Get<LocalDungeonPendingConfirmationState>()!);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!,owner.Snapshot.Get<LocalDungeonState>()!));
            // The next expected reply is a positive barrier after every cleanup;
            // any extra NOTI37 would break this sequence without a quiet timeout.
            string enteredFacts=await ConfirmationFacts(f);long entryRevision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
            await LocalEntryTests.Send(client,117,Boss(owner:player).CompleteBody.ToArray(),sequence);
            Check.Bytes([1,1,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,120,[],sequence);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
            Check.Equal(enteredFacts,await ConfirmationFacts(f));
            Check.Equal(entryRevision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(5,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),sequence);
            var expectedResult=new byte[16];expectedResult[6]=23;expectedResult[7]=1;expectedResult[8]=1;
            uint elapsed=owner.Snapshot.Get<LocalDungeonState>()!.ClearElapsedMilliseconds;
            BinaryPrimitives.WriteUInt32LittleEndian(expectedResult.AsSpan(1),elapsed);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedResult.AsSpan(9),f.Account.Selected!.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedResult.AsSpan(11),elapsed);
            Check.Bytes(expectedResult,(await LocalEntryTests.ReadExpected(client,0,34,sequence)).Body);
            Check.Bytes(expectedExperience,(await LocalEntryTests.ReadExpected(client,0,37,sequence)).Body);
            var expectedReward=new byte[269];expectedReward[139]=1;expectedReward[159]=1;expectedReward[203]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(151),80);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(205),100);
            Check.Bytes(expectedReward,(await LocalEntryTests.ReadExpected(client,0,35,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,36,sequence);sequence++;
            await LocalEntryTests.Send(client,69,[],sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,69,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,70,[],sequence);
            Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),(await LocalEntryTests.ReadExpected(client,1,70,sequence)).Body);sequence++;
            var beforeOption=owner.Snapshot;var beforeAccount=beforeOption.Get<LocalAccountSnapshot>()!;
            var beforeAssets=beforeOption.Get<LocalAssetsSnapshot>()!;var beforeSettlement=beforeOption.Get<LocalDungeonSettlementState>()!;
            Check.True(beforeSettlement.LayoutSent);Check.True(!beforeSettlement.EmptyCardRevealed);
            await Sql(f,"CREATE TRIGGER tcp_option_must_not_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='native option confirmation must be read-only'");
            // Independent native menu synchronization vector: this does not exit
            // or emit scene teardown, and the observed path has no C71 request.
            await LocalEntryTests.Send(client,72,[2,2,1],sequence);
            Check.Bytes([1,2,2],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,120,[],sequence);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
            Check.True(ReferenceEquals(beforeAccount,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(beforeAssets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            Check.True(ReferenceEquals(beforeOption.Get<LocalDungeonState>(),owner.Snapshot.Get<LocalDungeonState>()));
            Check.True(ReferenceEquals(beforeSettlement,owner.Snapshot.Get<LocalDungeonSettlementState>()));
            Check.True(ReferenceEquals(beforeOption.Get<LocalTownRecovery>(),owner.Snapshot.Get<LocalTownRecovery>()));
            await Sql(f,"DROP TRIGGER tcp_option_must_not_save");
            await LocalEntryTests.Send(client,72,[1,2,1],sequence);
            Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);
            var area=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(area,beforeAccount.Selected!.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(2),38);area[6]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(7),450);BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(9),234);area[11]=5;
            Check.Bytes(area,(await LocalEntryTests.ReadExpected(client,0,23,sequence)).Body);
            var town=Convert.FromHexString("260101000000C201EA000500");
            BinaryPrimitives.WriteUInt16LittleEndian(town.AsSpan(4),beforeAccount.Selected.Id);
            Check.Bytes(town,(await LocalEntryTests.ReadExpected(client,0,24,sequence)).Body);sequence++;
            var returnedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;var returnedAssets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(returnedAccount));
            Check.Equal(beforeAccount.Selected.Revision+1,returnedAccount.Selected!.Revision);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Experience,returnedAccount.Selected.Gameplay.Progression.Experience);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Sp,returnedAccount.Selected.Gameplay.Progression.Sp);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Tp,returnedAccount.Selected.Gameplay.Progression.Tp);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Fatigue,returnedAccount.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(beforeAssets.Gold,returnedAssets.Gold);Check.Equal(beforeAssets.Coin,returnedAssets.Coin);Check.Equal(beforeAssets.Cera,returnedAssets.Cera);
            await LocalEntryTests.Send(client,72,[1,3,1],sequence++);
            await LocalEntryTests.Send(client,120,[],sequence);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
            Check.Equal(returnedAccount,owner.Snapshot.Get<LocalAccountSnapshot>()!);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(returnedAccount));
            // A real C35 is the only restoration barrier. Verify the complete
            // expected packet order, then use C120 to prove recovery is drained.
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(699,284),sequence);
            var restoredActor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,0);
            Check.Equal((byte)2,restoredActor.Level);Check.Equal(beforeAccount.Selected.Id,restoredActor.Id);
            await LocalEntryTests.ReadExpected(client,0,2,sequence);
            var bag=(await LocalEntryTests.ReadExpected(client,0,13,sequence)).Body;
            Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(11)));Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(164)));
            foreach(ushort opcode in new ushort[]{14,53,13,13})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);
            var restoredPlayer=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,1);
            Check.Equal(beforeAccount.Selected.Id,restoredPlayer.Id);Check.Equal(120UL,restoredPlayer.Experience);
            // Recovery restores mailbox pages without a second unread alarm; that is
            // owned by LocalMailAlarm. The heartbeat below detects any extra packet.
            foreach(ushort opcode in new ushort[]{13,13,105,14,14,14,97})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);
            Check.Bytes(Convert.FromHexString("0E00000008131204080B10031204080B1003"),(await LocalEntryTests.ReadExpected(client,0,19,sequence)).Body);
            Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(client,0,561,sequence)).Body);
            Check.Bytes(Convert.FromHexString("0400000008151002"),(await LocalEntryTests.ReadExpected(client,0,21,sequence)).Body);
            var cleared=await LocalEntryTests.ReadExpected(client,0,356,0);Check.True(cleared.Compressed);
            var expectedFlags=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expectedFlags,30000);
            Check.Bytes(expectedFlags,Compression.Expand(cleared.Body));
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,0,120,sequence)).Body);sequence++;
            Check.True(!owner.Snapshot.Get<LocalTownRecovery>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!));
            await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            var cold=await f.ColdStoreAsync();var durable=await cold.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            var assets=await cold.ReadAssetsAsync(durable,deadline.Token);
            Check.Equal(120UL,durable.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)2,durable.Selected.Level);
            Check.Equal(6,assets.Receipts.Count);Check.Equal(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision,durable.Selected.Revision);
            async Task ConfirmationBarrier()
            {
                await LocalEntryTests.Send(client,120,[],sequence);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
                Check.Equal(saved,await ConfirmationFacts(f));
                foreach(Type state in new[]{typeof(LocalAccountSnapshot),typeof(LocalAssetsSnapshot),typeof(LocalDungeonState),typeof(LocalDungeonSettlementState),typeof(LocalDungeonPendingConfirmationState)})
                    Check.True(ReferenceEquals(beforeConfirmation.Modules!.GetValueOrDefault(state),owner.Snapshot.Modules!.GetValueOrDefault(state)));
            }
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();
            await owner.DisposeAsync();Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            await f.CheckStoppedServerStorageAsync();
        }
    }
    private static byte[] GoldRewardVector(uint normal,uint champion,uint superChampion,uint boss,uint gold)
    {
        // Independent native offsets: group0 begins at159; its item0/gold tuple
        // inserts eight bytes before the remaining groups and fixed reward tail.
        var body=new byte[269];body[139]=1;body[159]=1;body[203]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(143),champion);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(147),superChampion);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(151),boss);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(164),gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(205),checked(normal+champion+superChampion+boss));
        return body;
    }
    private sealed class CardRewards(uint gold=37,LocalDungeonCardRewardPlan? frozen=null) : ILocalDungeonCardRewardCatalog
    {
        public string Hash=>new('C',64);
        public List<(Guid Run,uint Weight)> Calls { get; }=[];
        public byte? LastRankPoint {get;private set;}
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills,byte rankPoint)
        {LastRankPoint=rankPoint;return Plan(run,weightedKills);}
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)
        {
            Calls.Add((run.RunId,weightedKills));
            return frozen??new("SyntheticFreeGold/v1",Hash,gold);
        }
    }
    private static LocalDungeonFreeCardCommand Free(bool automatic=false)
    {
        var dto=LocalDungeonSettlementPackets.ReadCard(automatic?[0]:[0,0]);
        return new(dto.Member,dto.Automatic,dto.CompleteBody);
    }
    private static LocalDungeonPaidCardCommand Paid()=>new(0,ImmutableArray.Create<byte>(1,0));
    // Synthetic independent eight-member native71 groups: free owner, paid
    // owner, zero paid-item count, zero flag. Empty is a legitimate paid group.
    private static byte[] EmptyCardVector(bool free,bool paid)
    {
        string first=(free,paid) switch
        {(true,false)=>"0100FF0000",(false,true)=>"01FF000000",(true,true)=>"0100000000",_=>throw new InvalidDataException("No revealed card in this vector")};
        return Convert.FromHexString(first+"FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000");
    }
    private static async Task SaveAssets(Fixture f,LocalAssetsSnapshot planned)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task<Fixture> RewardFixture(string name,CardRewards rewards,ulong initialExperience=0)
    {
        var f=await Seed(name,initialExperience:initialExperience);
        try
        {
            await Kill(f,402);await Kill(f,403);
            await Execute(f,Boss(),rewards:rewards);await Execute(f,Play(),rewards:rewards);
            await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:rewards);return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    // Deliberately predates FreeCardReward. Its raw JSON is the old durable
    // result grammar, not the new production writer with a null argument.
    private sealed record LegacyResult(uint ElapsedMilliseconds,byte RankPoint,ImmutableArray<uint> MonsterExperienceTotals,uint ClearExperienceAward=0);
    private static async Task FreeGold()
    {
        await using var legacy=await Seed("legacy-free");await Kill(legacy,402);await Kill(legacy,403);await Execute(legacy,Boss());
        var entry=LocalDungeonSettlementRules.ReadEntry(legacy.Account,legacy.Assets,legacy.Run);
        Check.Equal(JsonSerializer.Serialize(new LegacyResult(entry.ElapsedMilliseconds,0,entry.MonsterExperienceTotals)),
            legacy.Assets.Receipts[LocalDungeonSettlementRules.EntryKey(legacy.Run)].Result);
        string oldJson=JsonSerializer.Serialize(new LegacyResult(entry.ElapsedMilliseconds,23,entry.MonsterExperienceTotals));
        Check.True(!oldJson.Contains("FreeCardReward",StringComparison.Ordinal));
        var oldInput=entry with {Body=Convert.ToBase64String(Play().CompleteBody.AsSpan())};
        await SaveAssets(legacy,LocalAssetMutations.PlanChange(legacy.Account,legacy.Assets,[],[],new(),
            new(LocalDungeonSettlementRules.ResultKey(legacy.Run),JsonSerializer.Serialize(oldInput),oldJson)));
        var updatedCatalog=new CardRewards();long legacyRevision=legacy.Account.Selected!.Revision;
        var oldReplay=await Execute(legacy,Play(),rewards:updatedCatalog);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,oldReplay.Result);Check.True(oldReplay.Receipt!.FreeCardReward is null);
        await Execute(legacy,new LocalDungeonCardLayoutCommand(),rewards:updatedCatalog);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(legacy,Free(),rewards:updatedCatalog)).Result);
        Check.Equal(0,updatedCatalog.Calls.Count);Check.Equal(legacyRevision,legacy.Account.Selected.Revision);
        Check.Equal(0L,legacy.Assets.Gold);Check.True(!legacy.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(legacy.Run)));
        Check.Equal(oldJson,(await legacy.Store.ReadAssetsAsync(legacy.Account,default)).Receipts[LocalDungeonSettlementRules.ResultKey(legacy.Run)].Result);

        var catalog=new CardRewards();await using var f=await RewardFixture("free-frozen",catalog);
        Check.Equal(1,catalog.Calls.Count);Check.Equal((f.Run.RunId,5U),catalog.Calls[0]);Check.Equal(0L,f.Assets.Gold);
        long resultRevision=f.Account.Selected!.Revision;string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
        Check.Equal(37U,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!.FreeCardReward!.Gold);
        var replay=await Execute(f,Play(),rewards:catalog);Check.Equal(LocalDungeonSettlementStatus.ResultReplay,replay.Result);
        Check.Equal(1,catalog.Calls.Count);Check.Equal(resultRevision,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()),catalog);
        var pending=await executor.ExecuteAsync(Free(),f.Context,default);
        Check.True(pending.Prepared is not null);Check.True(!f.Settlement!.EmptyCardRevealed);Check.Equal(0L,f.Assets.Gold);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,((LocalDungeonSettlementOutcome)f.Apply(pending).Outcome!).Result);
        Check.Equal(37L,f.Assets.Gold);Check.Equal(resultRevision+1,f.Account.Selected.Revision);
        var claim=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)];Check.Equal(f.Assets.Revision,claim.Revision);Check.True(claim.Grants.IsEmpty);
        Check.Equal(37U,JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(claim.Result)!.Gold);
        string receipt=JsonSerializer.Serialize(claim);long claimedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(true),rewards:catalog)).Result);
        Check.Equal(claimedRevision,f.Account.Selected.Revision);Check.Equal(37L,f.Assets.Gold);
        // Replay must project the current wallet after another legitimate asset change.
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:-26)));
        long spentRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:catalog)).Result);
        Check.Equal(spentRevision,f.Account.Selected.Revision);Check.Equal(11L,f.Assets.Gold);Check.Equal(1,catalog.Calls.Count);
        Check.Equal(receipt,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)]));
        Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        var cold=await f.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var savedAssets=await cold.ReadAssetsAsync(saved,default);
        Check.Equal(11L,savedAssets.Gold);Check.Equal(100UL,saved.Selected!.Gameplay.Progression.Experience);
        f.Account=saved;f.Assets=savedAssets;
        // Durable entitlement must survive loss of both result/layout flags.
        // A newer catalog cannot reopen a claimed result or award its new plan.
        var replacement=new CardRewards(999);
        executor=new(cold,cold,new FoundationExecutor(),replacement);
        foreach(SessionCommand command in new SessionCommand[]{Play(),Free(),Free(true)})
        {
            f.Settlement=null;
            var replayed=await executor.ExecuteAsync(command,f.Context,default);
            Check.True(replayed.Prepared is null,"A claimed cold replay unexpectedly prepared a write");
            var outcome=(LocalDungeonSettlementOutcome)f.Apply(replayed).Outcome!;
            Check.Equal(command is LocalDungeonPlayResultCommand?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.FreeCard,outcome.Result);
            Check.True(outcome.Settlement!.ResultSent && outcome.Settlement.EmptyCardRevealed);
            Check.True(!outcome.Settlement.LayoutSent);Check.Equal(37U,outcome.Receipt!.FreeCardReward!.Gold);
            Check.Equal(spentRevision,f.Account.Selected!.Revision);Check.Equal(11L,outcome.Assets!.Gold);
            Check.Equal(receipt,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)]));
            Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
            var durable=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.Equal(spentRevision,durable.Selected!.Revision);Check.Equal(11L,(await cold.ReadAssetsAsync(durable,default)).Gold);
        }
        Check.Equal(0,replacement.Calls.Count);Check.Equal(1,catalog.Calls.Count);
    }
    private static async Task FreeGoldFailures()
    {
        var gatedCatalog=new CardRewards();await using var gated=await RewardFixture("free-result-gates",gatedCatalog);
        long gatedRevision=gated.Account.Selected!.Revision;var original=gated.Assets.Receipts;
        string resultKey=LocalDungeonSettlementRules.ResultKey(gated.Run);var resultReceipt=original[resultKey];
        var resultInput=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(resultReceipt.Input)!;
        var resultValue=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(resultReceipt.Result)!;
        var malformed=new (string Name,LocalRewardReceipt Receipt)[]
        {
            ("different run",resultReceipt with {Input=JsonSerializer.Serialize(resultInput with {RunId=Guid.NewGuid()})}),
            ("future revision",resultReceipt with {Revision=checked(gated.Assets.Revision+1)}),
            ("unexpected grants",resultReceipt with {Grants=[new(Guid.NewGuid(),11,0,9,1)]}),
            ("different key",resultReceipt with {Key=resultKey+":foreign"}),
            ("incomplete report",resultReceipt with {Input=JsonSerializer.Serialize(resultInput with {Body=Convert.ToBase64String(new byte[41])})}),
            ("rank differs from report",resultReceipt with {Result=JsonSerializer.Serialize(resultValue with {RankPoint=24})}),
            ("invalid frozen reward",resultReceipt with {Result=JsonSerializer.Serialize(resultValue with {FreeCardReward=resultValue.FreeCardReward! with {Gold=0}})})
        };
        var gatedExecutor=new LocalDungeonSettlementExecutor(gated.Store,gated.Store,new LocalRevivalExecutor(gated.Store,new FoundationExecutor()),gatedCatalog);
        var commands=new SessionCommand[]{Play(),new LocalDungeonCardScrollCommand(),new LocalDungeonCardLayoutCommand(),Free(),Free(true),Paid(),
            new LocalDungeonSettlementExitCommand(2,2,ImmutableArray.Create<byte>(2,2,1)),
            new LocalDungeonSettlementExitCommand(1,2,ImmutableArray.Create<byte>(1,2,1))};
        // Poison actual persisted receipts, so the gate cannot be satisfied by
        // the otherwise valid in-memory result/layout flags or asset snapshot.
        foreach(var invalid in malformed)
        {
            await SaveReceipts(gated,original.SetItem(resultKey,invalid.Receipt));
            foreach(var command in commands)
            {
                var effect=await gatedExecutor.ExecuteAsync(command,gated.Context,default);
                Check.True(effect.Prepared is null,invalid.Name+" unexpectedly prepared "+command.GetType().Name);
                var rejected=(LocalDungeonSettlementOutcome)effect.Outcome!;
                Check.Equal(LocalDungeonSettlementStatus.Rejected,rejected.Result);Check.True(rejected.StateChanges.IsEmpty);
                Check.Equal(gatedRevision,gated.Account.Selected.Revision);Check.Equal(0L,gated.Assets.Gold);
                Check.True(!gated.Settlement!.EmptyCardRevealed && gated.Settlement.ExitOption is null);
                var durable=await gated.Store.ReadLocalEntryAsync(gated.Account.OwnerGuid,gated.Account.Epoch,default);
                var durableAssets=await gated.Store.ReadAssetsAsync(durable,default);
                Check.Equal(gatedRevision,durable.Selected!.Revision);Check.Equal(0L,durableAssets.Gold);
                Check.Equal(JsonSerializer.Serialize(invalid.Receipt),JsonSerializer.Serialize(durableAssets.Receipts[resultKey]));
                Check.True(!durableAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(gated.Run)));
                Check.True(!durableAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(gated.Run)));
            }
        }
        await SaveReceipts(gated,original);Check.Equal(1,gatedCatalog.Calls.Count);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(gated,Free(),rewards:gatedCatalog)).Result);
        Check.Equal(gatedRevision+1,gated.Account.Selected.Revision);Check.Equal(37L,gated.Assets.Gold);Check.Equal(1,gatedCatalog.Calls.Count);

        var catalog=new CardRewards();await using var f=await RewardFixture("free-rollback",catalog);
        long before=f.Account.Selected!.Revision;string plan=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
        await Sql(f,"CREATE TRIGGER free_claim_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-free-card%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='free claim rollback'; END IF; END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Free(),rewards:catalog)).Result);
        Check.Equal(before,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);Check.True(!f.Settlement!.EmptyCardRevealed);
        var rolledBack=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(!rolledBack.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
        Check.Equal(plan,rolledBack.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        await Sql(f,"DROP TRIGGER free_claim_fail");
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(true),rewards:catalog)).Result);Check.Equal(37L,f.Assets.Gold);
        Check.Equal(1,catalog.Calls.Count);

        var overflowCatalog=new CardRewards();await using var overflow=await RewardFixture("free-overflow",overflowCatalog);
        await SaveAssets(overflow,LocalAssetMutations.PlanChange(overflow.Account,overflow.Assets,[],[],new(Gold:uint.MaxValue-36L)));
        long overflowRevision=overflow.Account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(overflow,Free(),rewards:overflowCatalog)).Result);
        Check.Equal(overflowRevision,overflow.Account.Selected.Revision);Check.Equal(uint.MaxValue-36L,overflow.Assets.Gold);
        Check.True(!overflow.Settlement!.EmptyCardRevealed);Check.True(!overflow.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(overflow.Run)));
        Check.Equal(overflow.Assets.Gold,(await overflow.Store.ReadAssetsAsync(overflow.Account,default)).Gold);

        var fencedCatalog=new CardRewards();await using var fenced=await RewardFixture("free-fence",fencedCatalog);
        var stale=fenced.Context;var executor=new LocalDungeonSettlementExecutor(fenced.Store,fenced.Store,new FoundationExecutor(),fencedCatalog);
        var wrongOwner=await executor.ExecuteAsync(Free(),stale with {SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)wrongOwner.Outcome!).Result);Check.True(wrongOwner.Prepared is null);
        await SaveAssets(fenced,LocalAssetMutations.PlanChange(fenced.Account,fenced.Assets,[],[],new(Gold:1)));
        var retired=await executor.ExecuteAsync(Free(),stale,default);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)retired.Outcome!).Result);Check.True(retired.Prepared is null);
        Check.Equal(1L,(await fenced.Store.ReadAssetsAsync(fenced.Account,default)).Gold);
        Check.True(!fenced.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(fenced.Run)));

        var unknownCatalog=new CardRewards();await using var unknown=await RewardFixture("free-unknown",unknownCatalog);
        var cause=new IOException("Synthetic free-card result lost after actual COMMIT");long priorRevision=unknown.Account.Selected!.Revision;
        executor=new(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),unknownCatalog);
        var pending=await executor.ExecuteAsync(Free(true),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown free claim COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.Equal(0L,unknown.Assets.Gold);Check.True(!unknown.Settlement!.EmptyCardRevealed);
        var cold=await unknown.ColdStoreAsync();var actualOwner=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        var actualAssets=await cold.ReadAssetsAsync(actualOwner,default);
        Check.Equal(37L,actualAssets.Gold);Check.Equal(priorRevision+1,actualOwner.Selected!.Revision);
        Check.True(actualAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(unknown.Run)));
        unknown.Account=actualOwner;unknown.Assets=actualAssets;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(unknown,Free(),rewards:unknownCatalog)).Result);
        Check.Equal(priorRevision+1,unknown.Account.Selected.Revision);Check.Equal(37L,unknown.Assets.Gold);Check.Equal(1,unknownCatalog.Calls.Count);
    }
    private static async Task FreeGoldWeight()
    {
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,1),new(14,1,2),new(15,1,0)]);
        await using var f=await Seed("free-cleanup-weight",room,ulong.MaxValue);await Kill(f,403);
        foreach(ushort actor in new ushort[]{402,404,405})await Kill(f,actor);
        await Cleanup(f,406);
        Check.Equal(ulong.MaxValue,f.Account.Selected!.Gameplay.Progression.Experience);Check.True(f.Run.DungeonCleared);
        foreach(ushort actor in new ushort[]{402,403,404,405})
            Check.Equal(0U,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,actor).ExperienceAward);
        Check.Equal((ushort)403,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,406).CleanupBossActor);
        var catalog=new CardRewards();await Execute(f,Boss(),rewards:catalog);await Execute(f,Play(),rewards:catalog);
        Check.Equal(1,catalog.Calls.Count);Check.Equal((f.Run.RunId,9U),catalog.Calls[0]);Check.Equal(0L,f.Assets.Gold);
        await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:catalog);
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:catalog)).Result);Check.Equal(37L,f.Assets.Gold);
        Check.Equal(ulong.MaxValue,f.Account.Selected.Gameplay.Progression.Experience);
    }
    private static async Task EmptyPaid()
    {
        foreach(bool freeFirst in new[]{false,true})
        {
            var catalog=new CardRewards();await using var f=await RewardFixture("empty-paid-"+freeFirst,catalog);
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:11,Coin:2,Cera:3)));
            if(freeFirst)await Execute(f,Free(),rewards:catalog);
            var before=f.Account;var assets=f.Assets;var run=f.Run;long revision=before.Selected!.Revision;
            string character=JsonSerializer.Serialize(before.Selected with {Revision=0});
            string items=JsonSerializer.Serialize(LocalItemRules.All(assets));
            string frozen=assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result;
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),catalog);
            var pending=await executor.ExecuteAsync(Paid(),f.Context,default);
            Check.True(pending.Prepared is not null);Check.True(!f.Settlement!.PaidCardRevealed);
            Check.True(ReferenceEquals(before,f.Account));Check.True(ReferenceEquals(assets,f.Assets));
            Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(run)));
            var paid=(LocalDungeonSettlementOutcome)f.Apply(pending).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,paid.Result);
            Check.True(f.Settlement!.PaidCardRevealed);Check.Equal(freeFirst,f.Settlement.EmptyCardRevealed);
            Check.Equal(revision+1,f.Account.Selected!.Revision);Check.Equal(assets.Gold,f.Assets.Gold);
            Check.Equal(assets.Coin,f.Assets.Coin);Check.Equal(assets.Cera,f.Assets.Cera);Check.Equal(run,f.Run);
            Check.Equal(character,JsonSerializer.Serialize(f.Account.Selected with {Revision=0}));
            Check.Equal(items,JsonSerializer.Serialize(LocalItemRules.All(f.Assets)));
            Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result);
            Check.Equal(freeFirst,f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)));
            var receipt=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(run)];
            Check.Equal(f.Assets.Revision,receipt.Revision);Check.True(receipt.Grants.IsEmpty);
            var input=JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptInput>(receipt.Input)!;
            Check.Equal("local100-zero-price-empty-paid-v1",input.Version);Check.Equal(run.Owner,input.Owner);Check.Equal(run.Epoch,input.Epoch);
            Check.Equal(run.CharacterId,input.CharacterId);Check.Equal(run.RunId,input.RunId);
            Check.Equal(LocalDungeonSettlementRules.ResultKey(run),input.ResultKey);Check.Equal((byte)0,input.Member);Check.Equal("AQA=",input.Body);
            Check.Equal(new LocalDungeonPaidCardReceiptResult(0,0,0),JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(receipt.Result)!);
            string claimed=JsonSerializer.Serialize(receipt);

            // An exact lower-row replay cannot save, debit or claim the upper row.
            await Sql(f,"CREATE TRIGGER paid_replay_no_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='paid replay wrote'");
            var duplicate=await executor.ExecuteAsync(Paid(),f.Context,default);Check.True(duplicate.Prepared is null);
            Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,((LocalDungeonSettlementOutcome)f.Apply(duplicate).Outcome!).Result);
            Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(assets.Gold,f.Assets.Gold);
            Check.Equal(claimed,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(run)]));
            var conflict=await executor.ExecuteAsync(new LocalDungeonPaidCardCommand(0,ImmutableArray.Create<byte>(1,0,99)),f.Context,default);
            Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
            Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(assets.Gold,f.Assets.Gold);
            await Sql(f,"DROP TRIGGER paid_replay_no_save");
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:catalog)).Result);
            Check.Equal(48L,f.Assets.Gold);Check.True(f.Settlement!.EmptyCardRevealed && f.Settlement.PaidCardRevealed);
            long bothRevision=f.Account.Selected.Revision;
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(true),rewards:catalog)).Result);
            Check.Equal(bothRevision,f.Account.Selected.Revision);Check.Equal(48L,f.Assets.Gold);Check.Equal(1,catalog.Calls.Count);
            Check.Equal(1,f.Assets.Receipts.Keys.Count(key=>key==LocalDungeonSettlementRules.FreeCardKey(run)));
            Check.Equal(1,f.Assets.Receipts.Keys.Count(key=>key==LocalDungeonSettlementRules.PaidCardKey(run)));

            // Keep the current run, but discard online settlement flags and read
            // a new store. Both rows must follow receipts and the current wallet.
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:-9)));
            var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            f.Assets=await cold.ReadAssetsAsync(f.Account,default);long coldRevision=f.Account.Selected!.Revision;
            var replacement=new CardRewards(999);executor=new(cold,cold,new FoundationExecutor(),replacement);
            foreach(SessionCommand command in new SessionCommand[]{Paid(),Free(),Play()})
            {
                f.Settlement=null;var replay=await executor.ExecuteAsync(command,f.Context,default);
                Check.True(replay.Prepared is null);var outcome=(LocalDungeonSettlementOutcome)f.Apply(replay).Outcome!;
                Check.Equal(command is LocalDungeonPaidCardCommand?LocalDungeonSettlementStatus.EmptyPaidCard:
                    command is LocalDungeonPlayResultCommand?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.FreeCard,outcome.Result);
                Check.True(f.Settlement!.PaidCardRevealed && f.Settlement.EmptyCardRevealed);Check.True(!f.Settlement.LayoutSent);
                Check.Equal(coldRevision,f.Account.Selected.Revision);Check.Equal(39L,f.Assets.Gold);
                Check.Equal(2L,f.Assets.Coin);Check.Equal(3L,f.Assets.Cera);
                Check.Equal(claimed,JsonSerializer.Serialize(f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(run)]));
                Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result);
                var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
                Check.Equal(coldRevision,saved.Selected!.Revision);Check.Equal(39L,(await cold.ReadAssetsAsync(saved,default)).Gold);
            }
            Check.Equal(0,replacement.Calls.Count);Check.Equal(1,catalog.Calls.Count);
        }
    }
    private static async Task EmptyPaidFailures()
    {
        var catalog=new CardRewards();await using var f=await RewardFixture("empty-paid-failure",catalog);
        var layout=f.Settlement!;f.Settlement=layout with {LayoutSent=false};
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Paid(),rewards:catalog)).Result);f.Settlement=layout;
        var receipts=f.Assets.Receipts;await SaveReceipts(f,receipts.Remove(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Paid(),rewards:catalog)).Result);await SaveReceipts(f,receipts);
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),catalog);
        foreach(var invalid in new LocalDungeonPaidCardCommand[]{new(1,ImmutableArray.Create<byte>(1,0)),new(0,default),
            new(0,ImmutableArray.Create<byte>(0,0)),new(0,ImmutableArray.Create<byte>(1,1)),new(0,ImmutableArray.Create<byte>(1,0,0))})
        {
            var effect=await executor.ExecuteAsync(invalid,f.Context,default);Check.True(effect.Prepared is null);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)effect.Outcome!).Result);
            Check.True(!f.Settlement!.PaidCardRevealed);Check.Equal(0L,f.Assets.Gold);
        }
        var before=f.Account;var assets=f.Assets;var run=f.Run;
        await Sql(f,"CREATE TRIGGER paid_claim_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-empty-paid-card%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='paid claim rollback'; END IF; END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),rewards:catalog)).Result);
        Check.True(ReferenceEquals(before,f.Account));Check.True(ReferenceEquals(assets,f.Assets));Check.Equal(run,f.Run);
        Check.True(!f.Settlement!.PaidCardRevealed && !f.Settlement.EmptyCardRevealed);
        var rolledBack=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(!rolledBack.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(f.Run)));
        Check.True(!rolledBack.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));Check.Equal(0L,rolledBack.Gold);
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);Check.Equal(before.Selected!.Revision,saved.Selected!.Revision);
        await Sql(f,"DROP TRIGGER paid_claim_fail");
        Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,(await Execute(f,Paid(),rewards:catalog)).Result);
        Check.Equal(before.Selected.Revision+1,f.Account.Selected!.Revision);Check.Equal(0L,f.Assets.Gold);Check.Equal(1,catalog.Calls.Count);

        // The empty-row receipt cannot authorize a later priced/item schema.
        var committed=f.Assets.Receipts;string paidKey=LocalDungeonSettlementRules.PaidCardKey(f.Run);var paidReceipt=committed[paidKey];
        foreach(var invalid in new[]{new LocalDungeonPaidCardReceiptResult(1,0,0),new LocalDungeonPaidCardReceiptResult(0,0,1)})
        {
            await SaveReceipts(f,committed.SetItem(paidKey,paidReceipt with {Result=JsonSerializer.Serialize(invalid)}));
            var rejected=await executor.ExecuteAsync(Paid(),f.Context,default);Check.True(rejected.Prepared is null);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)rejected.Outcome!).Result);
            Check.Equal(before.Selected.Revision+1,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);
        }
        await SaveReceipts(f,committed);

        var stale=f.Context;var wrongOwner=await executor.ExecuteAsync(Paid(),stale with {SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)wrongOwner.Outcome!).Result);Check.True(wrongOwner.Prepared is null);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1)));
        var retired=await executor.ExecuteAsync(Paid(),stale,default);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)retired.Outcome!).Result);Check.True(retired.Prepared is null);
        Check.Equal(1L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);

        var unknownCatalog=new CardRewards();await using var unknown=await RewardFixture("empty-paid-unknown",unknownCatalog);
        var cause=new IOException("Synthetic empty paid-card result lost after actual COMMIT");long priorRevision=unknown.Account.Selected!.Revision;
        executor=new(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),unknownCatalog);
        var pending=await executor.ExecuteAsync(Paid(),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown paid claim COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.Equal(priorRevision,unknown.Account.Selected.Revision);Check.Equal(0L,unknown.Assets.Gold);
        Check.True(!unknown.Settlement!.PaidCardRevealed && !unknown.Settlement.EmptyCardRevealed);
        var cold=await unknown.ColdStoreAsync();unknown.Account=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        unknown.Assets=await cold.ReadAssetsAsync(unknown.Account,default);unknown.Settlement=null;
        Check.Equal(priorRevision+1,unknown.Account.Selected!.Revision);Check.Equal(0L,unknown.Assets.Gold);
        Check.True(unknown.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(unknown.Run)));
        Check.True(!unknown.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(unknown.Run)));
        executor=new(cold,cold,new FoundationExecutor(),unknownCatalog);var replay=await executor.ExecuteAsync(Paid(),unknown.Context,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,((LocalDungeonSettlementOutcome)unknown.Apply(replay).Outcome!).Result);
        Check.Equal(priorRevision+1,unknown.Account.Selected.Revision);Check.Equal(0L,unknown.Assets.Gold);
        Check.True(unknown.Settlement!.PaidCardRevealed && !unknown.Settlement.EmptyCardRevealed);Check.Equal(1,unknownCatalog.Calls.Count);
    }
    private static LocalDungeonPaidCardItemReward PaidItem()=>new(
        new LocalItemTemplate(811,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,new('E',64)){WornSlotIsNative=true},
        new(123456,45),new byte[119].ToImmutableArray(),[]);
    private static LocalDungeonPaidCardRewardPlan PaidPlan(uint cost=20,uint gold=7)
        =>new("SyntheticPaidCard/v1",new('D',64),cost,gold,[PaidItem()]);
    private sealed class PaidRewards(LocalDungeonPaidCardRewardPlan? reward=null) : ILocalDungeonPaidCardRewardCatalog
    {
        public string Hash=>new('D',64);
        public LocalDungeonPaidCardRewardPlan Reward=reward??PaidPlan();
        public List<(Guid Run,uint Weight)> Calls { get; }=[];
        public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)
        {Calls.Add((run.RunId,weightedKills));return Reward;}
    }
    private sealed class PaidCarryPolicy(long gold=uint.MaxValue,long weight=0) : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level)=>gold;
        public long ItemWeight(uint templateId)=>weight;
    }
    private static async Task<Fixture> PaidRewardFixture(string name,PaidRewards paid,CardRewards? free=null,long wallet=100,
        ILocalAssetCarryPolicy? carryPolicy=null)
    {
        var f=await Seed(name,carryPolicy:carryPolicy);
        try
        {
            await Kill(f,402);await Kill(f,403);
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:wallet,Coin:2,Cera:3)));
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),rewards:free,paidRewards:paid)).Result);
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:free,paidRewards:paid)).Result);
            Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:free,paidRewards:paid)).Result);return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static async Task PaidUnchanged(Fixture f,LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonSettlementState? settlement)
    {
        Check.True(ReferenceEquals(account,f.Account));Check.True(ReferenceEquals(assets,f.Assets));Check.Equal(settlement!,f.Settlement!);
        var saved=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(LocalAssetsRules.SameAccountFacts(account,saved));
        var actual=await f.Store.ReadAssetsAsync(saved,default);
        Check.True(LocalItemRules.SameAssets(assets,actual));Check.Equal(assets.Revision,actual.Revision);
    }
    private static async Task PaidRewardAtomic()
    {
        foreach(bool freeFirst in new[]{false,true})
        {
            var paid=new PaidRewards();var free=new CardRewards();await using var f=await PaidRewardFixture("paid-atomic-"+freeFirst,paid,free);
            string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!;
            Check.Equal(JsonSerializer.Serialize(PaidPlan()),JsonSerializer.Serialize(result.PaidCardReward));
            Check.Equal(1,paid.Calls.Count);Check.Equal((f.Run.RunId,5U),paid.Calls.Single());
            Check.Equal(100L,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
            Check.True(f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Grants.IsEmpty);
            paid.Reward=PaidPlan(999,999);
            var replay=await Execute(f,Play(),rewards:free,paidRewards:paid);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,replay.Result);
            Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
            if(freeFirst)await Execute(f,Free(),rewards:free,paidRewards:paid);
            var before=f.Account;var assets=f.Assets;var run=f.Run;
            string character=JsonSerializer.Serialize(before.Selected! with {Revision=0});
            var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),free,paid);
            var pending=await executor.ExecuteAsync(Paid(),f.Context,default);
            Check.True(pending.Prepared is not null,((LocalDungeonSettlementOutcome?)pending.Outcome)?.Reason??"Paid claim not prepared");
            Check.True(ReferenceEquals(before,f.Account));Check.True(ReferenceEquals(assets,f.Assets));
            Check.True(!f.Settlement!.PaidCardRevealed);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
            Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(run)));
            var accepted=(LocalDungeonSettlementOutcome)f.Apply(pending).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.PaidCard,accepted.Result);
            Check.Equal(assets.Gold-20+7,f.Assets.Gold);Check.Equal(assets.Coin,f.Assets.Coin);Check.Equal(assets.Cera,f.Assets.Cera);
            Check.Equal(before.Selected!.Revision+1,f.Account.Selected!.Revision);Check.Equal(run,f.Run);
            Check.Equal(character,JsonSerializer.Serialize(f.Account.Selected with {Revision=0}));
            Check.True(f.Settlement!.PaidCardRevealed);Check.Equal(freeFirst,f.Settlement.EmptyCardRevealed);
            var item=LocalItemRules.All(f.Assets).Single();var expected=PaidItem();
            Check.True(item.InstanceId!=Guid.Empty);Check.Equal(expected.Template,item.Template);Check.Equal(expected.Attributes,item.Attributes);
            Check.Bytes(expected.Raw119.ToArray(),item.Raw119.ToArray());Check.True(item.Detail.IsEmpty);Check.Equal(1U,item.Count);
            Check.Equal((byte)0,item.Location);Check.Equal((ushort)9,item.Slot);
            var claim=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(run)];
            Check.Equal(f.Assets.Revision,claim.Revision);Check.Equal(new LocalAssetGrantResult(item.InstanceId,811,0,9,1),claim.Grants.Single());
            Check.Equal(new LocalDungeonPaidCardReceiptResult(20,7,1),JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(claim.Result)!);
            Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(run)].Result);
            string claimed=JsonSerializer.Serialize(claim);long revision=f.Assets.Revision;
            await Sql(f,"CREATE TRIGGER paid_item_replay_no_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='paid replay wrote'");
            var duplicate=await executor.ExecuteAsync(Paid(),f.Context,default);Check.True(duplicate.Prepared is null);
            Check.Equal(LocalDungeonSettlementStatus.PaidCard,((LocalDungeonSettlementOutcome)f.Apply(duplicate).Outcome!).Result);
            Check.Equal(revision,f.Assets.Revision);Check.Equal(claimed,JsonSerializer.Serialize(f.Assets.Receipts[claim.Key]));
            await Sql(f,"DROP TRIGGER paid_item_replay_no_save");
            if(!freeFirst)await Execute(f,Free(),rewards:free,paidRewards:paid);
            Check.Equal(124L,f.Assets.Gold);Check.True(f.Settlement!.EmptyCardRevealed&&f.Settlement.PaidCardRevealed);
            // A legitimate sale removes the original UID; replay must retain the current bag and wallet.
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(item.InstanceId,1,item)],[],new(Gold:3)));
            var cold=await f.ColdStoreAsync();f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            f.Assets=await cold.ReadAssetsAsync(f.Account,default);f.Settlement=null;revision=f.Assets.Revision;
            var replacement=new PaidRewards(PaidPlan(500,500));executor=new(cold,cold,new FoundationExecutor(),new CardRewards(999),replacement);
            await Sql(f,"CREATE TRIGGER paid_item_cold_no_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cold replay wrote'");
            foreach(SessionCommand command in new SessionCommand[]{Paid(),Play(),Free(true)})
            {
                f.Settlement=null;duplicate=await executor.ExecuteAsync(command,f.Context,default);Check.True(duplicate.Prepared is null);
                var outcome=(LocalDungeonSettlementOutcome)f.Apply(duplicate).Outcome!;
                Check.Equal(command is LocalDungeonPaidCardCommand?LocalDungeonSettlementStatus.PaidCard:
                    command is LocalDungeonPlayResultCommand?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.FreeCard,outcome.Result);
                Check.Equal(127L,outcome.Assets!.Gold);Check.True(LocalItemRules.All(outcome.Assets).IsEmpty);
                Check.Equal(revision,f.Assets.Revision);Check.True(f.Settlement!.PaidCardRevealed&&f.Settlement.EmptyCardRevealed);
                Check.Equal(claimed,JsonSerializer.Serialize(f.Assets.Receipts[claim.Key]));
            }
            Check.Equal(0,replacement.Calls.Count);Check.Equal(1,paid.Calls.Count);Check.Equal(1,free.Calls.Count);
            Check.Equal(1,f.Assets.Receipts.Keys.Count(k=>k==LocalDungeonSettlementRules.PaidCardKey(run)));
        }
    }
    private static async Task PaidRewardLimits()
    {
        var paid=new PaidRewards(PaidPlan(20,100));await using var f=await PaidRewardFixture("paid-gross-funds",paid,wallet:0);
        foreach(long balance in new[]{0L,19L})
        {
            if(balance!=f.Assets.Gold)await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:balance-f.Assets.Gold)));
            var account=f.Account;var assets=f.Assets;var state=f.Settlement;
            var effect=await new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),null,paid).ExecuteAsync(Paid(),f.Context,default);
            Check.True(effect.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)effect.Outcome!).Result);
            await PaidUnchanged(f,account,assets,state);
        }
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1)));
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);Check.Equal(100L,f.Assets.Gold);
        var fullPaid=new PaidRewards();await using var full=await PaidRewardFixture("paid-full",fullPaid);var sample=PaidItem();
        int capacity=LocalItemRules.BagLastSlot(sample.Template,full.Assets)-sample.Template.FirstBagSlot+1;
        var grants=Enumerable.Repeat(new LocalAssetGrant(sample.Template,1,sample.Attributes,sample.Raw119,sample.Detail),capacity).ToImmutableArray();
        await SaveAssets(full,LocalAssetMutations.PlanChange(full.Account,full.Assets,[],grants,new()));
        var fullAccount=full.Account;var fullAssets=full.Assets;var fullState=full.Settlement;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(full,Paid(),paidRewards:fullPaid)).Result);
        await PaidUnchanged(full,fullAccount,fullAssets,fullState);
        foreach(var (name,plan,wallet,policy) in new (string,LocalDungeonPaidCardRewardPlan,long,ILocalAssetCarryPolicy?)[]
        {
            ("weight",PaidPlan(),100,new PaidCarryPolicy(weight:long.MaxValue)),
            ("carry-gold",PaidPlan(20,50),100,new PaidCarryPolicy(gold:100)),
            ("wallet-overflow",PaidPlan(20,50),uint.MaxValue,null)
        })
        {
            var catalog=new PaidRewards(plan);await using var limited=await PaidRewardFixture("paid-"+name,catalog,wallet:wallet,carryPolicy:policy);
            var account=limited.Account;var assets=limited.Assets;var state=limited.Settlement;
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(limited,Paid(),paidRewards:catalog)).Result);
            await PaidUnchanged(limited,account,assets,state);Check.Equal(1,catalog.Calls.Count);
        }
    }
    private static async Task PaidRewardFailures()
    {
        var paid=new PaidRewards();await using var f=await PaidRewardFixture("paid-failures",paid);var account=f.Account;var assets=f.Assets;var state=f.Settlement;
        await Sql(f,"CREATE TRIGGER paid_item_insert_fail BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='paid item rollback after wallet update'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:paid)).Result);
        await PaidUnchanged(f,account,assets,state);await Sql(f,"DROP TRIGGER paid_item_insert_fail");
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),null,paid);
        var wrongOwner=await executor.ExecuteAsync(Paid(),f.Context with {SessionId=Guid.NewGuid()},default);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)wrongOwner.Outcome!).Result);
        var stale=f.Context;await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1)));
        var retired=await executor.ExecuteAsync(Paid(),stale,default);Check.True(retired.Prepared is null);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)retired.Outcome!).Result);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(f.Run)));
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);Check.Equal(88L,f.Assets.Gold);
        var unknownPaid=new PaidRewards();await using var unknown=await PaidRewardFixture("paid-unknown",unknownPaid);
        var cause=new IOException("Synthetic paid item COMMIT result lost");account=unknown.Account;assets=unknown.Assets;state=unknown.Settlement;
        executor=new(unknown.Store,new UnknownStore(unknown.Store,cause),new FoundationExecutor(),null,unknownPaid);
        var pending=await executor.ExecuteAsync(Paid(),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown paid COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.True(ReferenceEquals(account,unknown.Account));Check.True(ReferenceEquals(assets,unknown.Assets));Check.Equal(state!,unknown.Settlement!);
        var cold=await unknown.ColdStoreAsync();unknown.Account=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        unknown.Assets=await cold.ReadAssetsAsync(unknown.Account,default);unknown.Settlement=null;
        Check.Equal(account.Selected!.Revision+1,unknown.Account.Selected!.Revision);Check.Equal(87L,unknown.Assets.Gold);
        var item=LocalItemRules.All(unknown.Assets).Single();var receipt=unknown.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(unknown.Run)];
        Check.Equal(item.InstanceId,receipt.Grants.Single().InstanceId);string saved=JsonSerializer.Serialize(receipt);long revision=unknown.Assets.Revision;
        var replacement=new PaidRewards(PaidPlan(500,500));executor=new(cold,cold,new FoundationExecutor(),null,replacement);
        var replay=await executor.ExecuteAsync(Paid(),unknown.Context,default);Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,((LocalDungeonSettlementOutcome)unknown.Apply(replay).Outcome!).Result);
        Check.Equal(revision,unknown.Assets.Revision);Check.Equal(87L,unknown.Assets.Gold);Check.Equal(item.InstanceId,LocalItemRules.All(unknown.Assets).Single().InstanceId);
        Check.Equal(saved,JsonSerializer.Serialize(unknown.Assets.Receipts[receipt.Key]));Check.Equal(0,replacement.Calls.Count);
    }
    private static async Task PaidRewardReceipts()
    {
        var paid=new PaidRewards();await using var f=await PaidRewardFixture("paid-receipts",paid);
        var layout=f.Settlement!;f.Settlement=layout with {LayoutSent=false};
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Paid(),paidRewards:paid)).Result);f.Settlement=layout;
        foreach(var bad in new LocalDungeonPaidCardCommand[]{new(1,[1,0]),new(0,default),new(0,[0,0]),new(0,[1,1]),new(0,[1,0,0])})
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,bad,paidRewards:paid)).Result);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        string key=LocalDungeonSettlementRules.PaidCardKey(f.Run),resultKey=LocalDungeonSettlementRules.ResultKey(f.Run);
        var original=f.Assets.Receipts;var claim=original[key];var resultReceipt=original[resultKey];
        var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(resultReceipt.Result)!;var reward=result.PaidCardReward!;
        var account=f.Account;long revision=f.Assets.Revision;
        foreach(var changed in new[]
        {
            claim with {Key=key+":forged"},claim with {Revision=0},claim with {Revision=revision+1},claim with {Grants=[]},
            claim with {Grants=[claim.Grants.Single() with {InstanceId=Guid.Empty}]},
            claim with {Grants=[claim.Grants.Single() with {TemplateId=812}]},
            claim with {Grants=[claim.Grants.Single() with {Granted=2}]},
            claim with {Result=JsonSerializer.Serialize(new LocalDungeonPaidCardReceiptResult(0,0,0))},
            LocalDungeonSettlementRules.PaidCardReceipt(f.Run) with {Revision=revision}
        })
        {
            await SaveReceipts(f,original.SetItem(key,changed));
            var effect=await new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),null,paid).ExecuteAsync(Paid(),f.Context,default);
            Check.True(effect.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)effect.Outcome!).Result);
            Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(87L,f.Assets.Gold);
        }
        foreach(var changed in new[]
        {
            reward with {Cost=21},reward with {Gold=8},reward with {ResourceHash=new('F',64)},reward with {Items=[]},
            reward with {Items=[reward.Items.Single() with {Attributes=reward.Items.Single().Attributes with {QualitySeed=123457}}]},
            reward with {Items=[reward.Items.Single() with {Attributes=reward.Items.Single().Attributes with {Reinforcement=1}}]},
            reward with {Items=[reward.Items.Single() with {Detail=[1]}]}
        })
        {
            await SaveReceipts(f,original.SetItem(resultKey,resultReceipt with {Result=JsonSerializer.Serialize(result with {PaidCardReward=changed})}));
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Paid(),paidRewards:paid)).Result);
            Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(87L,f.Assets.Gold);
        }
        await SaveReceipts(f,original);Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));
        var free=new CardRewards();await using var legacy=await RewardFixture("paid-legacy-result",free);await Execute(legacy,Paid(),rewards:free);
        string legacyResult=legacy.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(legacy.Run)].Result;
        string legacyClaim=JsonSerializer.Serialize(legacy.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(legacy.Run)]);
        var update=new PaidRewards();long oldRevision=legacy.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(legacy,Play(),rewards:free,paidRewards:update)).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyPaidCard,(await Execute(legacy,Paid(),rewards:free,paidRewards:update)).Result);
        Check.Equal(0,update.Calls.Count);Check.Equal(oldRevision,legacy.Assets.Revision);Check.Equal(0L,legacy.Assets.Gold);
        Check.True(LocalItemRules.All(legacy.Assets).IsEmpty);Check.Equal(legacyResult,legacy.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(legacy.Run)].Result);
        Check.Equal(legacyClaim,JsonSerializer.Serialize(legacy.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(legacy.Run)]));
    }
    private static async Task PaidRewardUnavailable()
    {
        var reward=new LocalDungeonPaidCardRewardPlan("SyntheticUnsupported/v1",new('D',64),0,0,[],"Unsupported ordinary instance detail");
        var paid=new PaidRewards(reward);await using var f=await PaidRewardFixture("paid-unavailable",paid,wallet:0);
        string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;paid.Reward=PaidPlan();
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(0L,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).IsEmpty);Check.True(f.Settlement!.PaidCardRevealed);
        var claim=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];Check.True(claim.Grants.IsEmpty);
        Check.Equal(new LocalDungeonPaidCardReceiptResult(0,0,0),JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(claim.Result)!);
        long revision=f.Assets.Revision;Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);Check.Equal(1,paid.Calls.Count);
    }
    private static byte[] PaidCardVector(bool free,uint gold=7)
    {
        // Independent native71 layout: gold7 and ordinary item811/count1,
        // then the member flag and seven complete unclaimed member groups.
        var body=new byte[49];body[0]=1;body[1]=free?(byte)0:(byte)255;body[3]=2;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12),811);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16),1);
        for(int member=1;member<8;member++){body[17+member*4]=255;body[18+member*4]=255;}
        return body;
    }
    private static byte[] PaidBagUpdateVector(uint gold,bool item)
    {
        var body=new byte[3+(item?2:1)*153];body[1]=item?(byte)2:(byte)1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),gold);
        if(item)PaidItemRowVector().CopyTo(body,156);return body;
    }
    private static byte[] PaidItemRowVector()
    {
        var row=new byte[119];row[0]=9;BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),811);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),123456);row[11]=45;return row;
    }
    private static byte[] PaidFullBagVector(uint gold,ushort expansion,bool item)
    {
        var body=new byte[5+(item?3:2)*153];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),expansion);
        body[3]=item?(byte)3:(byte)2;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11),gold);
        body[158]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(160),1);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(164),2);
        if(item)PaidItemRowVector().CopyTo(body,311);return body;
    }
    private static async Task PaidRewardTcp()
    {
        foreach(bool freeFirst in new[]{false,true})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var sink=new MemorySink();
            var bootstrap=new SyntheticBootstrapExecutor();var paid=new PaidRewards();var free=new CardRewards();
            await using var owner=new GameSession(8,bootstrap);await using var f=await Seed("paid-tcp-"+freeFirst,owner:owner.Id,token:deadline.Token);
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100,Coin:2,Cera:3)));
            var quests=new LocalGameplayRulesTests.QuestCatalog();TcpServer? server=null;
            using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
            var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(entry.Routes()),quests);
            server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var registration=deadline.Token.Register(client.Dispose);
            try
            {
                await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
                bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,
                    new LocalRevivalExecutor(f.Store,new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters())),free,paid);
                await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort seq=1;
                await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);
                await LocalEntryTests.ReadExpected(client,0,34,seq);await LocalEntryTests.ReadExpected(client,0,37,seq);
                var resultVector=GoldRewardVector(20,0,0,80,37);BinaryPrimitives.WriteUInt32LittleEndian(resultVector.AsSpan(175),20);
                Check.Bytes(resultVector,(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body);
                await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
                Check.Equal(100L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.IsEmpty);
                await LocalEntryTests.Send(client,70,[],seq);
                Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),(await LocalEntryTests.ReadExpected(client,1,70,seq)).Body);seq++;
                if(freeFirst)
                {
                    await LocalEntryTests.Send(client,71,[0,0],seq);
                    Check.Bytes(EmptyCardVector(true,false),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                    Check.Bytes(PaidBagUpdateVector(137,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);seq++;
                }
                var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;uint balance=freeFirst?124U:87U;
                await LocalEntryTests.Send(client,71,[1,0],seq);
                Check.Bytes(PaidCardVector(freeFirst),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                Check.Bytes(PaidBagUpdateVector(balance,true),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);
                Check.Bytes(PaidFullBagVector(balance,f.Assets.BagExpansion,true),(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);seq++;
                var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;long revision=assets.Revision;
                Check.Equal(before.Selected!.Revision+1,revision);Check.Equal((long)balance,assets.Gold);
                Check.Equal(before.Selected.Gameplay.Progression,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression);
                var item=LocalItemRules.All(assets).Single();var receipt=assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];
                Check.Equal(item.InstanceId,receipt.Grants.Single().InstanceId);string receiptJson=JsonSerializer.Serialize(receipt);
                await Sql(f,"CREATE TRIGGER paid_tcp_replay_no_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='TCP paid replay wrote'");
                await LocalEntryTests.Send(client,71,[1,0],seq);
                Check.Bytes(PaidCardVector(freeFirst),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                Check.Bytes(PaidBagUpdateVector(balance,true),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);
                Check.Bytes(PaidFullBagVector(balance,f.Assets.BagExpansion,true),(await LocalEntryTests.ReadExpected(client,0,13,seq)).Body);seq++;
                await LocalEntryTests.Send(client,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);seq++;
                Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);await Sql(f,"DROP TRIGGER paid_tcp_replay_no_save");
                if(!freeFirst)
                {
                    await LocalEntryTests.Send(client,71,[0,0],seq);
                    Check.Bytes(PaidCardVector(true),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
                    Check.Bytes(PaidBagUpdateVector(124,false),(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);seq++;
                }
                await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),seq);seq++;
                await LocalEntryTests.Send(client,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);
                assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(124L,assets.Gold);
                Check.Equal(item.InstanceId,LocalItemRules.All(assets).Single().InstanceId);Check.Equal(receiptJson,JsonSerializer.Serialize(assets.Receipts[receipt.Key]));
                Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.PaidCardRevealed&&owner.Snapshot.Get<LocalDungeonSettlementState>()!.EmptyCardRevealed);
                Check.Equal(1,paid.Calls.Count);Check.Equal(1,free.Calls.Count);
                var saved=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
                var durable=await f.Store.ReadAssetsAsync(saved,deadline.Token);Check.Equal(124L,durable.Gold);
                Check.Equal(item.InstanceId,LocalItemRules.All(durable).Single().InstanceId);Check.Equal(receiptJson,JsonSerializer.Serialize(durable.Receipts[receipt.Key]));
            }
            finally
            {
                int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
                Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
                foreach(int port in new[]{channel,game}.Where(port=>port>0))
                {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
                await f.CheckStoppedServerStorageAsync();
            }
        }
    }
    private static Task FreeGoldTcp()=>FreeGoldTcp(false);
    private static async Task FreeGoldTcp(bool automatic,uint gold=37,bool clearExp=false,bool namedRank=false,bool blocked=false,bool rentalClear=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();var rewards=new CardRewards(gold);
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await Seed("free-tcp",namedRank?new(0,0,901,[new(50000,1,0),new(12,1,3)]):null,owner:owner.Id,token:deadline.Token,
            carryPolicy:blocked?new PaidCarryPolicy(gold-1):null);
        var play=namedRank?RankedPlay():Play();
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests)),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner,automatic?new LocalDeathLifecycle(new CardTestLifecycle()):null);
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            bootstrap.Fixture=f;
            bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
                new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                    new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)),gold==0?null:rewards,clearExperience:namedRank?new RankedExp():clearExp?new ClearExpCatalog():null,
                progression:new LocalGameplayRulesTests.ProgressionCatalog(),rental:rentalClear?new RentalClearCatalog():null);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);ushort seq=1;
            foreach(var (actor,experience) in new (ushort,ulong)[]{(402,namedRank?60UL:20UL),(403,namedRank?140UL:100UL)})
            {
                await LocalEntryTests.Send(client,39,Death(actor,f.Account.Selected!.Id).CompleteBody.ToArray(),seq);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,seq)).Body);
                var growth=await LocalEntryTests.ReadExpected(client,0,37,seq);Check.Equal(91,growth.Body.Length);
                Check.Equal(experience,BinaryPrimitives.ReadUInt64LittleEndian(growth.Body.AsSpan(1)));seq++;
            }
            await LocalEntryTests.Send(client,117,Boss().CompleteBody.ToArray(),seq);
            Check.Bytes([1,1,147,1],(await LocalEntryTests.ReadExpected(client,0,115,seq)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,seq)).Body);seq++;
            await LocalEntryTests.Send(client,46,play.CompleteBody.ToArray(),seq);
            if(rentalClear)Check.Bytes([1,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(client,0,976,seq)).Body);
            Check.Equal(16,(await LocalEntryTests.ReadExpected(client,0,34,seq)).Body.Length);
            var resultGrowth=await LocalEntryTests.ReadExpected(client,0,37,seq);Check.Equal(91,resultGrowth.Body.Length);
            Check.Equal(namedRank?308UL:clearExp?200UL:100UL,BinaryPrimitives.ReadUInt64LittleEndian(resultGrowth.Body.AsSpan(1)));
            var expectedClear=GoldRewardVector(20,0,0,80,gold);if(clearExp)expectedClear[0]=100;
            if(namedRank)expectedClear=NamedRankGoldVector(gold);
            Check.Bytes(expectedClear,(await LocalEntryTests.ReadExpected(client,0,35,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,36,seq);seq++;
            Check.Equal(0L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(gold==0?0:1,rewards.Calls.Count);
            await LocalEntryTests.Send(client,69,[],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,69,seq)).Body);seq++;
            await LocalEntryTests.Send(client,70,[],seq);
            Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),(await LocalEntryTests.ReadExpected(client,1,70,seq)).Body);seq++;
            var beforePaid=owner.Snapshot.Get<LocalAccountSnapshot>()!;long resultRevision=beforePaid.Selected!.Revision;
            if(blocked)
            {
                await LocalEntryTests.Send(client,71,[0,0],seq);
                Check.Bytes(Convert.FromHexString("000000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000FFFF0000"),
                    (await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);seq++;
                Check.Equal(resultRevision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            }
            await LocalEntryTests.Send(client,71,[1,0],seq);
            Check.Bytes(EmptyCardVector(false,true),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);seq++;
            // A positive heartbeat barrier catches any unintended wallet, EXP,
            // free-card claim or town packet sent for the zero-price empty row.
            await LocalEntryTests.Send(client,120,[],seq);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);seq++;
            Check.Equal(resultRevision+1,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(beforePaid.Selected.Gameplay.Progression,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression);
            Check.Equal(0L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
            Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.PaidCardRevealed);
            Check.True(!owner.Snapshot.Get<LocalDungeonSettlementState>()!.EmptyCardRevealed);
            var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;var run=owner.Snapshot.Get<LocalDungeonState>()!;
            await LocalEntryTests.Send(client,72,[2,2,1],seq);Check.Bytes([1,2,2],(await LocalEntryTests.ReadExpected(client,1,72,seq)).Body);seq++;
            Check.Equal(before.Selected!.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal(run,owner.Snapshot.Get<LocalDungeonState>()!);Check.True(owner.Snapshot.Get<LocalDungeonSettlementState>()!.ExitOption is null);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(before)!=true);Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            if(blocked)
            {
                var unclaimed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                while(owner.Snapshot.Get<LocalDungeonSettlementState>()?.FreeCardTimeoutBlocked!=true)
                {
                    Check.True(owner.Snapshot.Active,"Card capacity refusal disconnected its owner");
                    await Task.Delay(25,deadline.Token);
                }
                await LocalEntryTests.Send(client,120,[],seq);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);seq++;
                Check.Equal(unclaimed.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
                Check.Equal(JsonSerializer.Serialize(unclaimed.Receipts),JsonSerializer.Serialize(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts));
                Check.True(!owner.Snapshot.Get<LocalDungeonSettlementState>()!.EmptyCardRevealed);
                await LocalEntryTests.Send(client,72,[1,2,1],seq);
                Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(client,1,72,seq)).Body);
                await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq);seq++;
                await LocalEntryTests.Send(client,120,[],seq);
                Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,seq)).Body);
                Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
                Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
                var returned=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
                var savedAssets=await f.Store.ReadAssetsAsync(returned,deadline.Token);
                Check.Equal(0L,savedAssets.Gold);
                Check.True(!savedAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)));
                Check.True(savedAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                Check.True(savedAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(run)));
                return;
            }
            var wallet=new byte[156];wallet[1]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(9),gold);
            // This positive response barrier also catches premature23/24 caused by preview.
            if(!automatic)await LocalEntryTests.Send(client,71,[0,0],seq);Check.Bytes(EmptyCardVector(true,true),(await LocalEntryTests.ReadExpected(client,1,71,automatic?(ushort)0:seq)).Body);
            if(gold!=0)Check.Bytes(wallet,(await LocalEntryTests.ReadExpected(client,0,14,automatic?(ushort)0:seq)).Body);seq++;
            long claimedRevision=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision;
            await LocalEntryTests.Send(client,71,[0],seq);Check.Bytes(EmptyCardVector(true,true),(await LocalEntryTests.ReadExpected(client,1,71,seq)).Body);
            if(gold!=0)Check.Bytes(wallet,(await LocalEntryTests.ReadExpected(client,0,14,seq)).Body);seq++;
            Check.Equal(claimedRevision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.Equal((long)gold,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(gold==0?0:1,rewards.Calls.Count);
            await LocalEntryTests.Send(client,46,play.CompleteBody.ToArray(),seq);
            if(rentalClear)Check.Bytes([1,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(client,0,976,seq)).Body);
            seq++;
            await LocalEntryTests.Send(client,69,[],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,69,seq)).Body);seq++;
            Check.Equal(claimedRevision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            await LocalEntryTests.Send(client,72,[1,2,1],seq);Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(client,1,72,seq)).Body);
            await LocalEntryTests.ReadExpected(client,0,23,seq);await LocalEntryTests.ReadExpected(client,0,24,seq);
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);Check.True(owner.Snapshot.Active);
            var saved=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);var assets=await f.Store.ReadAssetsAsync(saved,deadline.Token);
            Check.Equal(rentalClear?1u:0u,assets.RentalPoints);
            Check.Equal((long)gold,assets.Gold);Check.Equal(gold==0?0:1,assets.Receipts.Keys.Count(key=>key.StartsWith("dungeon-free-card:",StringComparison.Ordinal)));
            Check.Equal(1,assets.Receipts.Keys.Count(key=>key.StartsWith("dungeon-empty-paid-card:",StringComparison.Ordinal)));
            Check.Equal(namedRank?308UL:clearExp?200UL:100UL,saved.Selected!.Gameplay.Progression.Experience);
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();await owner.DisposeAsync();
            Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            await f.CheckStoppedServerStorageAsync();
        }
    }
    private static async Task Sql(Fixture f,string sql)
    {
        await using var db=await f.OpenSqlAsync();
        using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
    }
    private sealed class UnknownStore(ILocalAssetsStore inner,IOException cause) : ILocalAssetsStore
    {
        public Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAbaddonHistoryAsync(expected,token);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token),cause);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonRentalRewardAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,LocalDungeonState run,ILocalWeaponRentalCatalog catalog,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareDungeonRentalRewardAsync(expected,before,character,next,run,catalog,token),cause);
        private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,IOException cause) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;public void Commit(){inner.Commit();throw cause;}public void Dispose()=>inner.Dispose();}
    }
    private static async Task Failures()
    {
        await using var f=await Seed("failure");await Kill(f,402);await Kill(f,403);long revision=f.Account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER settlement_fail BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF CONVERT(NEW.receipts_json USING utf8mb4) LIKE '%dungeon-settlement%' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='settlement rollback'; END IF; END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Boss())).Result);Check.Equal(revision,f.Account.Selected.Revision);
        var failed=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        await Sql(f,"DROP TRIGGER settlement_fail");Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var stale=f.Context;var account=f.Account;
        var changed=account.Selected! with {X=123,Revision=account.Selected!.Revision+1};
        using(var writer=await f.Store.PrepareSaveAsync(account,account with {Selected=changed,Characters=[changed]},false,default)){writer.Commit();f.Account=writer.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
        var conflict=await executor.ExecuteAsync(Play(),stale,default);Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
        var exception=new IOException("Synthetic post-COMMIT result lost");
        executor=new(f.Store,new UnknownStore(f.Store,exception),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(Play(),f.Context,default);Check.True(effect.Prepared is not null);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown commit was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(exception,actual));}}
        // A new store has no online state. It reads the actual receipt after unknown COMMIT.
        var coldStore=await f.ColdStoreAsync();var recovered=await coldStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var coldAssets=await coldStore.ReadAssetsAsync(recovered,default);Check.True(coldAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Check.Equal(100UL,recovered.Selected!.Gameplay.Progression.Experience);Check.Equal(f.Account.Selected!.Revision+1,recovered.Selected.Revision);
        f.Account=recovered;f.Assets=coldAssets;f.Run=LocalDungeonState.Empty;
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Play())).Result);
        await coldStore.ReleaseOwnerAsync(recovered.OwnerGuid,default);
        using(var login=await coldStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(100UL,f.Account.Characters[0].Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Boss())).Result);
    }
    private static LocalDungeonSettlementExitCommand ExitCommand(byte option,byte trailer=0,byte action=1)=>new(action,option,ImmutableArray.Create(action,option,trailer));
    private static async Task Exit()
    {
        await using var f=await Seed("exit");
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);await Execute(f,Play());
        var run=f.Run;var account=f.Account;var assets=f.Assets;var settlement=f.Settlement;
        var optionExecutor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        await Sql(f,"CREATE TRIGGER settlement_option_must_not_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='option confirmation must be read-only'");
        foreach(byte option in new byte[]{2,2,0,1,3})
        {
            var effect=await optionExecutor.ExecuteAsync(ExitCommand(option,1,2),f.Context,default);Check.True(effect.Prepared is null);
            var confirmation=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.ChoicePreview,confirmation.Result);ReadOnlyAssetPublication(confirmation,f.Account,assets);
            Check.True(ReferenceEquals(run,f.Run));Check.True(ReferenceEquals(account,f.Account));Check.True(LocalItemRules.SameAssets(assets,f.Assets));
            Check.True(ReferenceEquals(settlement,f.Settlement));Check.True(f.Recovery is null);
        }
        await Sql(f,"DROP TRIGGER settlement_option_must_not_save");
        await SaveReceipts(f,assets.Receipts.Remove(LocalDungeonSettlementRules.ResultKey(run)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);await SaveReceipts(f,assets.Receipts);
        var foreignOwner=await optionExecutor.ExecuteAsync(ExitCommand(2,1,2),f.Context with {SessionId=Guid.NewGuid()},default);
        Check.True(foreignOwner.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)foreignOwner.Outcome!).Result);
        foreach(var changed in new[]{ExitCommand(2,1,2) with {Action=1},ExitCommand(2,1,2) with {Option=1},ExitCommand(2,0,2)})
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,changed)).Result);
        var stale=f.Context;var moved=f.Account.Selected! with {X=123,Revision=f.Account.Selected!.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=moved,Characters=[moved]},false,default))
        {write.Commit();f.Account=write.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        var conflict=await optionExecutor.ExecuteAsync(ExitCommand(2,1,2),stale,default);
        Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(1))).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,new LocalDungeonFreeCardCommand());
        long revision=f.Account.Selected!.Revision;
        await Sql(f,"CREATE TRIGGER settlement_return_fail BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='settlement return rollback'");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(f.Settlement!.Current(f.Account,f.Run));Check.True(f.Recovery is null);
        await Sql(f,"DROP TRIGGER settlement_return_fail");
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2,1))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Recovery!.Current(f.Account));Check.Equal((byte?)2,f.Settlement!.ExitOption);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);
        Check.Equal(account.Selected!.Gameplay.Progression.Experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(account.Selected.Gameplay.Progression.Sp,f.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal(account.Selected.Gameplay.Progression.Tp,f.Account.Selected.Gameplay.Progression.Tp);
        Check.Equal(account.Selected.Gameplay.Progression.Fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(account.Selected.Gameplay.Progression.FatigueDay,f.Account.Selected.Gameplay.Progression.FatigueDay);
        Check.Equal(assets.Gold,f.Assets.Gold);Check.Equal(assets.Coin,f.Assets.Coin);Check.Equal(assets.Cera,f.Assets.Cera);
        long returnedRevision=f.Account.Selected.Revision;ulong experience=f.Account.Selected.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,ExitCommand(2,1))).Result);
        foreach(int repeat in new[]{0,1})
        {
            var confirmation=await Execute(f,ExitCommand(3,1));
            Check.Equal(LocalDungeonSettlementStatus.ExitConfirmed,confirmation.Result);
            ReadOnlyAssetPublication(confirmation,f.Account,f.Assets);Check.True(confirmation.Return is null);
        }
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(3))).Result);
        Check.Equal(returnedRevision,f.Account.Selected.Revision);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(0))).Result);
        // Real35's confirmation command is the only recovery release. No72 synthesizes it.
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var confirmed=f.Apply(await executor.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.True(confirmed.Outcome is LocalTownRecoveryOutcome {Restored:true});Check.True(!f.Recovery!.Current(f.Account));
        Check.Equal(returnedRevision,f.Account.Selected.Revision);
        var later=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Loading,2,[3],f.Run.Definition)
            {RunId=Guid.NewGuid()};f.Run=later;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(3,1))).Result);
        Check.Equal(later.RunId,f.Run.RunId);Check.Equal(returnedRevision,f.Account.Selected.Revision);
        // Native0/1 issue real15/16 immediately; no town35 precedes selection.
        foreach(byte option in new byte[]{0,1})
        {
            await using var other=await Seed("exit-option"+option);await Kill(other,402);await Kill(other,403);await Execute(other,Boss());await Execute(other,Play());
            var definition=other.Run.Definition!;var completedRun=other.Run.RunId;
            await Execute(other,new LocalDungeonCardLayoutCommand());
            var exit=await Execute(other,ExitCommand(option,1));
            Check.Equal(LocalDungeonSettlementStatus.Exited,exit.Result);
            Check.True(exit.Return!.Recovery is null);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            Check.True(!other.Recovery!.Current(other.Account));Check.Equal(LocalDungeonPhase.Idle,other.Run.Phase);
            Check.Equal((byte?)option,other.Settlement!.ExitOption);Check.Equal(3U,other.Settlement.ExitDungeon);
            long exitRevision=other.Account.Selected!.Revision;
            Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(other,ExitCommand(option,1))).Result);
            var outer=await Execute(other,ExitCommand(3,1));
            Check.Equal(option==1?LocalDungeonSettlementStatus.ExitConfirmed:LocalDungeonSettlementStatus.Rejected,outer.Result);
            if(option==1)ReadOnlyAssetPublication(outer,other.Account,other.Assets);
            else Check.True(outer.StateChanges.IsEmpty);
            Check.Equal(exitRevision,other.Account.Selected.Revision);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            var quests=new LocalGameplayRulesTests.QuestCatalog();
            var next=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),other.Store,quests,true)));
            if(option==0)
            {
                var refused=await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default);
                Check.True(refused.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            }
            var selector=other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            Check.True(selector.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened});
            var previousSettlement=other.Settlement;long beforeEntryRevision=other.Account.Selected.Revision;
            var rollbackNext=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),new RollbackStore(other.Store),quests,true)));
            var rollbackEntry=await rollbackNext.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(rollbackEntry.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var rolledBack=other.Apply(rollbackEntry);
            Check.True(rolledBack.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            Check.Equal(previousSettlement!,other.Settlement!);Check.Equal(LocalDungeonPhase.Selecting,other.Run.Phase);
            Check.Equal(beforeEntryRevision,other.Account.Selected.Revision);
            Check.Equal(beforeEntryRevision,(await other.Store.ReadLocalEntryAsync(other.Account.OwnerGuid,other.Account.Epoch,default)).Selected!.Revision);
            var entering=await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(entering.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var entered=other.Apply(entering);
            Check.True(entered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.True(other.Run.RunId!=completedRun);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            var replay=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default));
            Check.True(replay.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay});
            // Entry replay returns before any storage read, so no asset refresh is needed.
            Check.True(replay.Outcome!.StateChanges.IsEmpty);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            other.Apply(await next.ExecuteAsync(new LocalDungeonLoadedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonReturnCommand(),other.Context,default));
            Check.True(other.Recovery!.Current(other.Account));
            other.Apply(await next.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            var different=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default));
            Check.True(different.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.Equal(99U,other.Run.Definition!.Id);

            // The same native branch must preserve an unknown return COMMIT:
            // no callback publishes the transient exit or revives the old run.
            await using var unknown=await Seed("exit-unknown"+option);await Kill(unknown,402);await Kill(unknown,403);await Execute(unknown,Boss());await Execute(unknown,Play());
            await Execute(unknown,new LocalDungeonCardLayoutCommand());
            var cause=new IOException("Synthetic native option return COMMIT result lost");
            var store=new UnknownStore(unknown.Store,cause);
            var faulting=new LocalDungeonSettlementExecutor(unknown.Store,unknown.Store,new LocalRevivalExecutor(store,new FoundationExecutor()));
            var pending=await faulting.ExecuteAsync(ExitCommand(option),unknown.Context,default);
            Check.True(pending.Prepared is not null);Check.True(unknown.Settlement!.ExitOption is null);
            using(var prepared=pending.Prepared!)
            {try{prepared.Commit();throw new InvalidDataException("Unknown exit COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
            Check.True(unknown.Settlement!.ExitOption is null);Check.True(unknown.Recovery is null);
            var cold=await unknown.ColdStoreAsync();var saved=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
            var savedAssets=await cold.ReadAssetsAsync(saved,default);
            Check.Equal(100UL,saved.Selected!.Gameplay.Progression.Experience);Check.Equal(unknown.Account.Selected!.Revision+1,saved.Selected.Revision);
            Check.Equal(unknown.Assets.Receipts.Count,savedAssets.Receipts.Count);
            unknown.Account=saved;unknown.Assets=savedAssets;unknown.Run=LocalDungeonState.Empty;unknown.Settlement=null;
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(unknown,ExitCommand(option))).Result);
            Check.Equal(100UL,unknown.Account.Selected.Gameplay.Progression.Experience);
        }
    }
    private sealed class ExitCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3,99]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2&&id is 3 or 99?definition with {Id=id}:null;
    }
    private sealed class ExitTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>2;
    }
    private sealed class RollbackStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new RollbackWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token));
        private sealed class RollbackWrite(IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
            public void Commit(){inner.Dispose();throw new LocalEntryPersistenceException("SyntheticEntryCommitRolledBack",new IOException("The actual MySQL entry transaction was disposed before commit"));}
            public void Dispose()=>inner.Dispose();
        }
    }
}
