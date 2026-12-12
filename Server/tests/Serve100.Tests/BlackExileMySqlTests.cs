using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackExileMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Black Purgatory unlimited MySQL admission rewards keep rollback replay and cold read",()=>Black(true));
        yield return("Black Purgatory ordinary death uses the scoped SQL projection and rolls back a failed party member",BlackOrdinaryDeath);
        yield return("110CN Black Purgatory MySQL follower picks up a personal drop once across replay and cold read",BlackFollowerPickup);
        yield return("Exile unlimited MySQL admission rewards keep rollback replay and cold read",()=>Exile(true));
        yield return("Black Purgatory MySQL four selected owners atomically debit admit and persist full ordinary pet rewards through rollback retry replay and cold read",()=>Black());
        yield return("Exile MySQL original selected solo owner admits three native stages and persists complete rewards through rollback retry replay and cold read",()=>Exile());
    }
    private static async Task<LocalBlackPurgatoryCoordinator> EnterBlackRoom(Fixture f)
    {
        var source=new BlackPurgatoryEntryTests.MemoryCatalog(0,extraMonster:true);
        var clock=new ManualClock();
        var coordinator=new LocalBlackPurgatoryCoordinator(f.World,f.Store,f.Store,f.Store,source,f.Planner,timeProvider:clock,clock:()=>f.Now);
        var armed=await coordinator.ExecuteAsync(f.Leader,new LocalBlackPurgatoryStartCommand(),f.Token);
        Check.True(armed.Accepted,armed.Reason??"Black Purgatory arm failed");
        clock.Advance(TimeSpan.FromSeconds(5));
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId),f.Token)).Accepted);
        foreach(var player in f.Players)
            Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand(),f.Token)).Accepted);
        return coordinator;
    }

    private static async Task BlackFollowerPickup()
    {
        await using var f=await Fixture.Create(73,4,personalDrops:true);
        var coordinator=await EnterBlackRoom(f);
        var member=f.Players[^1];
        var death=Death(member.Run,member.Identity.Character,1);
        var killed=await coordinator.ExecuteAsync(member.Identity,death,f.Token);
        Check.True(killed.Accepted,killed.Reason??"Black Purgatory personal material death failed");
        var drop=member.Run.GroundDrops.Values.Single();
        Check.True(f.Players.Take(3).All(player=>player.Run.GroundDrops.IsEmpty));
        var body=new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(body,Client110DungeonModule.WireDrop110(drop).ObjectKey);
        var pickup=Client110DungeonModule.ResolvePickupCommand110(member.Run,Client110DungeonPackets.ReadGroundPickup(body));
        var accepted=(LocalDungeonPickupOutcome)(await member.Session.SubmitAsync(pickup,f.Token)).Outcome!;
        Check.True(accepted.Result==LocalDungeonPickupStatus.Accepted,accepted.Reason??"Personal pickup failed");
        Check.True(member.Run.GroundDrops.IsEmpty);
        var revision=member.Account.Selected!.Revision;
        var replay=(LocalDungeonPickupOutcome)(await member.Session.SubmitAsync(pickup,f.Token)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,replay.Result);
        var cold=await f.Cold(member.Account);
        Check.Equal(revision,cold.Account.Selected!.Revision);
        Check.Equal(1u,cold.Assets.Items.Single(item=>item.Template.TemplateId==3151).Count);
        Check.True(!(await f.Cold(f.Players[0].Account)).Assets.Items.Any(item=>item.Template.TemplateId==3151));
    }

    private sealed class PersonalMaterials:ILocalAwakeningMaterialDropCatalog
    {
        public string Hash=>new('F',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,DungeonDropIntegrationTests.SealTemplate(3151))];
    }

    private static async Task BlackOrdinaryDeath()
    {
        await using var f=await Fixture.Create(73,4);
        var coordinator=await EnterBlackRoom(f);
        var death=Death(f.Players[0].Run,f.Leader.Character,1);
        ushort actor=checked((ushort)death.ActorKey);
        string before=await f.Facts();
        await f.Trigger();
        try
        {
            var failed=await coordinator.ExecuteAsync(f.Leader,death,f.Token);
            Check.True(!failed.Accepted);
            Check.Equal(before,await f.Facts());
            Check.True(f.Players.All(player=>player.Run.DeadActors.IsEmpty));
        }
        finally {await f.Sql("DROP TRIGGER fail_black_exile_last");}

        var statements=new ConcurrentQueue<string>();
        LocalBlackPurgatoryResult killed;
        using(var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
            ActivityStopped=activity=>
            {
                if(activity.OperationName=="Execute"&&
                    (activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) is string sql)
                    statements.Enqueue(sql);
            }
        })
        {
            ActivitySource.AddActivityListener(listener);
            killed=await coordinator.ExecuteAsync(f.Leader,death,f.Token);
        }
        Check.True(killed.Accepted,killed.Reason??"Black Purgatory death retry failed");
        Check.Equal(8,statements.Count(sql=>sql.Contains("c.revision,c.level,c.state,c.job",StringComparison.Ordinal)));
        Check.True(!statements.Any(sql=>sql.Contains("local_item_assets",StringComparison.Ordinal)),
            "Ordinary Black Purgatory death without an inventory dependency must not read the bag");
        foreach(var player in f.Players)
        {
            Check.True(player.Run.DeadActors.Contains(actor));
            Check.True(!player.Run.DungeonCleared);
            var cold=await f.Cold(player.Account);
            Check.True(cold.Assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(player.Run,player.Run.Room!,actor)));
        }
    }
    private static async Task Black(bool unlimited=false)
    {
        await using var f=await Fixture.Create(73,4);var source=new BlackPurgatoryEntryTests.MemoryCatalog(0,unlimited);var observed=new RecordingStore(f.Store);
        var clock=new ManualClock();var coordinator=new LocalBlackPurgatoryCoordinator(f.World,f.Store,f.Store,observed,source,
            f.Planner,timeProvider:clock,clock:()=>f.Now,rewardCatalog:f.Rewards);
        var armed=await coordinator.ExecuteAsync(f.Leader,new LocalBlackPurgatoryStartCommand(),f.Token);Check.True(armed.Accepted,armed.Reason??"SQL arm failed");
        clock.Advance(TimeSpan.FromSeconds(5));var entered=await coordinator.ExecuteAsync(f.Leader,new LocalBlackPurgatoryClockCommand(armed.State!.ChallengeId),f.Token);
        Check.True(entered.Accepted,entered.Reason??"SQL black admission failed");Check.Equal(4,entered.Members.Length);
        foreach(var player in f.Players)
        {
            Check.Equal(LocalEntryPhase.Selected,player.Account.Phase);Check.Equal((ushort)126,player.Account.Selected!.Gameplay.Progression.Fatigue);
            var cold=await f.Cold(player.Account);Check.Equal(unlimited?(byte)0:(byte)1,LocalBlackPurgatoryEntryRules.Read(cold.Assets,f.Now).DailyUsed);
            Check.Equal(unlimited?1:3,cold.Assets.Receipts.Keys.Count(key=>key.StartsWith("black-purgatory-entry:",StringComparison.Ordinal)));
        }
        string admissionFacts=await f.Facts();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareBlackPurgatoryAsync(observed.BlackAdmission,f.Token);});
        Check.True(admissionFacts==await f.Facts(),"Stale Black admission changed SQL facts");
        async Task Load(){foreach(var player in f.Players)Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand(),f.Token)).Accepted);}
        await Load();var fallen=f.Players[1];
        Check.True((await coordinator.ExecuteAsync(fallen.Identity,new LocalPlayerDeathCommand(1,2,fallen.Identity.Character),f.Token)).Accepted);
        Check.Equal(0U,fallen.Account.Selected!.Gameplay.Progression.Hp);Guid retained=coordinator.For(f.Leader)!.Run.RunId;
        var retreat=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSettlementExitCommand(1,2,[1,2,1]),f.Token);Check.True(retreat.Accepted,retreat.Reason??"SQL Black recovery failed");
        foreach(var player in f.Players)
        {
            var restored=await f.Cold(player.Account);Check.Equal(100U,restored.Account.Selected!.Gameplay.Progression.Hp);Check.Equal((ushort)126,restored.Account.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(unlimited?(byte)0:(byte)1,LocalBlackPurgatoryEntryRules.Read(restored.Assets,f.Now).DailyUsed);Check.True(player.Session.Snapshot.Get<LocalTownRecovery>() is {RaidChannel:73});
            await player.Publish(LocalTownRecovery.Empty);
        }
        var resumed=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(source.Mode.DungeonId,true,0){Difficulty=2},f.Token);
        Check.True(resumed.Accepted,resumed.Reason??"SQL Black continuation failed");Check.Equal(retained,resumed.State!.Run.RunId);Check.True(f.Players.All(player=>player.Run.Death is null));
        await Load();
        Check.True((await coordinator.ExecuteAsync(fallen.Identity,new LocalPlayerDeathCommand(1,2,fallen.Identity.Character),f.Token)).Accepted);
        var dead=fallen.Run;
        await fallen.Publish(dead with {Death=dead.Death! with {Started=System.Diagnostics.Stopwatch.GetTimestamp()-11*System.Diagnostics.Stopwatch.Frequency}});
        Check.Equal("ExpiryIgnored",(await coordinator.ExecuteAsync(fallen.Identity,new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle),f.Token)).Status);
        Check.True((await coordinator.ExecuteAsync(f.Leader,Death(f.Players[0].Run,f.Leader.Character),f.Token)).Accepted);
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0),f.Token)).Accepted);await Load();
        var cleared=await coordinator.ExecuteAsync(f.Leader,Death(f.Players[0].Run,f.Leader.Character),f.Token);Check.True(cleared.Accepted,cleared.Reason??"SQL Black clear failed");
        Check.Equal(LocalBlackPurgatoryPhase.Cleared,cleared.State!.Phase);Check.Equal(0,f.Rewards.Draws);
        string before=await f.Facts();await f.Trigger();
        try {var failed=await coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand(),f.Token);Check.True(!failed.Accepted);Check.Equal(4,f.Rewards.Draws);Check.True(before==await f.Facts(),"Black late SQL reward failure did not roll back all members");}
        finally {await f.Sql("DROP TRIGGER fail_black_exile_last");}
        var reward=await coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand(),f.Token);Check.True(reward.Accepted,reward.Reason??"SQL Black reward retry failed");
        Check.Equal(4,f.Rewards.Draws);await f.RewardsCold(cleared.State.ChallengeId);
        var spectator=await f.Cold(fallen.Account);
        Check.Equal(0U,spectator.Account.Selected!.Gameplay.Progression.Hp);
        Check.True(spectator.Assets.Receipts.ContainsKey(LocalBlackExileRewardRules.ClaimKey(armed.State!.ChallengeId)));
        string committed=await f.Facts();var replay=await coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand(),f.Token);
        Check.Equal("RewardReplay",replay.Status);Check.True(committed==await f.Facts(),"Black reward replay changed SQL facts");
    }
    private static async Task Exile(bool unlimited=false)
    {
        await using var f=await Fixture.Create(72,1);
        // Retain a full route's worth of deaths in the unlimited reward receipt.
        string mobs=string.Concat(Enumerable.Repeat("42 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n",unlimited?16:0));
        ILocalExileCatalog source=ExileResourceTests.Catalog(readMap:_=>
            "[monster]\n"+mobs+"109010897 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n");
        if(unlimited)source=new UnlimitedExileCatalog(source);
        var clock=new ManualClock();var observed=new RecordingStore(f.Store);var coordinator=new LocalExileCoordinator(f.World,f.Store,f.Store,observed,source,f.Planner,
            peerReady:_=>true,timeProvider:clock,rewardCatalog:f.Rewards);var mode=source.Get(6)!;
        var armed=await coordinator.ExecuteAsync(f.Leader,new LocalExileStartCommand(),f.Token);Check.True(armed.Accepted,armed.Reason??"SQL Exile arm failed");
        clock.Advance(TimeSpan.FromSeconds(3));
        Check.Equal(LocalExilePhase.Running,(await coordinator.TickAsync(armed.State!.Challenge,f.Token)).State!.Phase);
        foreach(var dungeon in mode.Dungeons.Where(row=>row.Slot is 0 or 3 or 4))
        {
            Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0),f.Token)).Accepted);
            var entered=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(dungeon.Dungeon.Id,true,0){Difficulty=4},f.Token);
            Check.True(entered.Accepted,entered.Reason??"SQL Exile admission failed");
            var loaded=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand(),f.Token);
            Check.True(loaded.Accepted,loaded.Reason??"SQL Exile room loading failed");
            var run=f.Players[0].Run;
            for(int i=0;i<run.Room!.Monsters.Length;i++)
            {
                var killed=await coordinator.ExecuteAsync(f.Leader,Death(run,f.Leader.Character,i),f.Token);
                Check.True(killed.Accepted,killed.Reason??"SQL Exile committed death failed");
            }
            if(dungeon.Dungeon.Id!=mode.FinalDungeon.Dungeon.Id)
            {
                Check.True(f.Players[0].Session.Snapshot.Get<LocalTownRecovery>() is {RaidChannel:72});
                await f.Players[0].Publish(LocalTownRecovery.Empty);
            }
        }
        var state=coordinator.For(f.Leader)!;Check.Equal(LocalExilePhase.Cleared,state.Phase);Check.True(state.RewardsClaimed);Check.Equal(1,f.Rewards.Draws);
        var cold=await f.Cold(f.Players[0].Account);Check.Equal(LocalEntryPhase.Selected,cold.Account.Phase);
        Check.Equal((ushort)126,cold.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(unlimited?(byte)0:(byte)1,LocalExileEntryRules.Read(cold.Assets,100000381,f.Now).WeeklyUsed);
        string facts=await f.Facts();await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareExileAsync(observed.ExileAdmission!,f.Token);});
        Check.True(facts==await f.Facts(),"Stale Exile admission changed SQL facts");
        await f.RewardsCold(state.Challenge);
        if(unlimited)
        {
            var saved=await f.Cold(f.Players[0].Account);
            var mirror=saved.Assets.Receipts["black-exile-reward-count:challenge:"+state.Challenge.ToString("N")];
            Check.True(mirror.Input.Length>65536);
            var receipt=saved.Assets.Receipts[LocalBlackExileRewardRules.ClaimKey(state.Challenge)];
            Check.True(LocalItemRules.SameReceipt(receipt with {Key=mirror.Key},mirror));
        }
        facts=await f.Facts();Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalOculusMovieCompletedCommand(),f.Token)).Accepted);
        Check.True(facts==await f.Facts(),"Exile reward replay changed SQL facts");
    }
    private sealed class UnlimitedExileCatalog(ILocalExileCatalog source):ILocalExileCatalog
    {
        public ImmutableArray<LocalExileModeDefinition> Modes {get;}=source.Modes.Select(mode=>mode with
            {Rules=mode.Rules with {UnlimitedChallenges=true}}).ToImmutableArray();
        public LocalExileModeDefinition? Get(ushort id)=>Modes.SingleOrDefault(mode=>mode.Mode==id);
        public LocalExileDungeonDefinition? FindDungeon(uint id)=>Modes.SelectMany(mode=>mode.Dungeons).SingleOrDefault(row=>row.Dungeon.Id==id);
    }
    private static LocalDungeonDeathCommand Death(LocalDungeonState run,ushort owner,int index=0)
    {
        ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;body[^1]=0xA5;return new(actor,owner,body.ToImmutableArray());
    }
    private sealed class RecordingStore(MySqlStateStore store) : ILocalBlackPurgatoryStore,ILocalExileStore
    {
        public ImmutableArray<LocalBlackPurgatoryMemberCommit> BlackAdmission {get;private set;}
        public LocalExileWritePlan? ExileAdmission {get;private set;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members,CancellationToken token)
        {if(members[0].Admission is not null)BlackAdmission=members;return store.PrepareBlackPurgatoryAsync(members,token);}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan,CancellationToken token)
        {if(plan.Kind==LocalExileWriteKind.Admission)ExileAdmission=plan;return store.PrepareExileAsync(plan,token);}
    }
    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,CancellationTokenSource deadline,
        LocalPartyWorld world,List<Player> players,bool personalDrops) : IAsyncDisposable
    {
        public MySqlStateStore Store=>store;public LocalPartyWorld World=>world;public List<Player> Players=>players;public CancellationToken Token=>deadline.Token;
        public LocalPartyIdentity Leader=>players[0].Identity;public RewardSource Rewards {get;}=new();public DateTimeOffset Now {get;}=DateTimeOffset.UtcNow;
        public ICommandExecutor Planner(ILocalAssetsStore capture)=>new LocalDungeonCombatExecutor(capture,new Quests(),new Progression(),new Experience(),
            new LocalRevivalExecutor(capture,new LocalDungeonExecutor(store,new Towns(),new Dungeons(),new FoundationExecutor(),capture)),true,
            materialDrops:personalDrops?new PersonalMaterials():null,enableServerQuestDropRolls:false,nativeDropOnly:!personalDrops);
        public static async Task<Fixture> Create(ushort channel,int count,bool personalDrops=false)
        {
            var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));var database=await MySqlTestDatabase.CreateAsync(deadline.Token);
            MySqlWriteLease? lease=null;var players=new List<Player>();var world=new LocalPartyWorld();
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);var token=deadline.Token;
                for(int index=1;index<=count;index++)
                {
                    ICommandExecutor executor=new Publisher();
                    if(personalDrops)executor=new LocalPartyDungeonGuardExecutor(new LocalDungeonPickupExecutor(store,executor));
                    var session=new GameSession(16,executor);var player=new Player(session,channel);players.Add(player);LocalAccountSnapshot account;
                    using(var login=await store.PrepareLoginAsync(session.Id,$"cloud:{index}",token)){login.Commit();account=login.Proposed;}
                    using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
                    var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000).Add("hp_max",100).Add("mp_max",100));
                    using(var create=await store.PrepareCreateAsync(account,$"RaidSql{index}",new(0,stats,new('A',64)),1,token)){create.Commit();account=create.Proposed;}
                    using(var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token)){selected.Commit();account=selected.Proposed;}
                    var before=await store.ReadAssetsAsync(account,token);var character=account.Selected! with {Level=100,Gameplay=account.Selected!.Gameplay with
                        {Initialized=true,Progression=account.Selected.Gameplay.Progression with {Hp=100,Mp=100,Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)},
                         Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12361,1).Add(12392,1)}}};
                    using(var seed=await store.PrepareGameplayChangeAsync(account,before,character,before,token)){seed.Commit();account=seed.ProposedAccount;before=seed.ProposedAssets;}
                    using(var special=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.Selected},false,token)){special.Commit();account=special.Proposed;}
                    await player.Publish(account,before,new LocalChannelState(LocalChannelKind.SpecialLobby,true,channel==73?new(85,2,350,220,5):new(93,2,700,260,5))
                        {SpecialChannelId=channel,SelectionGeneration=1},new LocalDungeonActorSpace(session.Id,402));
                }
                var fixture=new Fixture(database,lease,store,deadline,world,players,personalDrops);ushort mode=channel==73?(ushort)0:(ushort)6;
                var set=await world.SetAsync(fixture.Leader,LocalPartyPreferences.Default with {Capacity=(byte)count,Difficulty=5,SemiRaidType=channel==73?(byte)8:(byte)7,SemiRaidMode=mode},token);
                Check.True(set.Accepted,set.Reason??"SQL fixture native party failed");
                foreach(var player in players.Skip(1)){Check.True((await world.InviteAsync(fixture.Leader,player.Identity,1,token)).Accepted);Check.True((await world.AnswerAsync(player.Identity,fixture.Leader.Character,true,token)).Accepted);}
                return fixture;
            }
            catch {foreach(var player in players)await player.Session.DisposeAsync();await world.DisposeAsync();if(lease is not null)await lease.DisposeAsync();await database.DisposeAsync();deadline.Dispose();throw;}
        }
        public async Task<LocalPartyDungeonMemberResult> Cold(LocalAccountSnapshot expected)
        {
            await database.Factory.ClearPoolAsync();var cold=new MySqlStateStore(lease);var account=await cold.ReadLocalEntryAsync(expected.OwnerGuid,expected.Epoch,Token);
            var assets=await cold.ReadAssetsAsync(account,Token);return new(account,assets);
        }
        public async Task RewardsCold(Guid challenge)
        {
            var ids=new HashSet<Guid>();var details=new HashSet<Guid>();var serials=new HashSet<uint>();
            foreach(var player in players)
            {
                var cold=await Cold(player.Account);Check.Equal(LocalEntryPhase.Selected,cold.Account.Phase);Check.True(LocalAssetsRules.SameAccountFacts(player.Account,cold.Account));
                var ordinary=LocalItemRules.All(cold.Assets).Single();Check.Equal(3U,ordinary.Count);Check.True(ordinary.InstanceId!=Guid.Empty&&ids.Add(ordinary.InstanceId));
                Check.Bytes(RewardSource.Ordinary.Raw119.ToArray(),ordinary.Raw119.ToArray());Check.Bytes(RewardSource.Ordinary.Detail.ToArray(),ordinary.Detail.ToArray());
                var pet=cold.Account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.True(pet.InstanceId!=Guid.Empty&&ids.Add(pet.InstanceId));
                Check.True(pet.Pet!.DetailId!=Guid.Empty&&details.Add(pet.Pet.DetailId)&&pet.Pet.NativeSerial>0&&serials.Add(pet.Pet.NativeSerial));
                Check.Bytes(RewardSource.Special.Core153.ToArray(),pet.Core153.ToArray());Check.Equal("SQL宠物",pet.Pet.Name);
                var receipt=cold.Assets.Receipts[LocalBlackExileRewardRules.ClaimKey(challenge)];Check.Equal(cold.Assets.Revision,receipt.Revision);
                Check.Equal(ordinary.InstanceId,receipt.Grants.Single().InstanceId);Check.Equal(pet.InstanceId,receipt.SpecialGrants.Single().InstanceId);
                Check.Equal(pet.Pet.DetailId,receipt.SpecialGrants.Single().Pet!.DetailId);Check.Equal(pet.Pet.NativeSerial,receipt.SpecialGrants.Single().Pet!.NativeSerial);
            }
        }
        public Task Trigger()=>Sql($"CREATE TRIGGER fail_black_exile_last BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={players[^1].Account.Selected!.Id} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='isolated raid rollback'; END IF; END");
        public async Task Sql(string text){await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();command.CommandText=text;await command.ExecuteNonQueryAsync(Token);}
        public async Task<string> Facts()
        {
            await using var db=await database.Factory.OpenAsync(Token);using var command=db.CreateCommand();command.CommandText="SELECT CONCAT(account,':',HEX(owner),':',epoch,':',phase,':',asset_revision) FROM local_entry_accounts ORDER BY account; SELECT CONCAT(id,':',revision,':',HEX(gameplay_json)) FROM local_entry_characters ORDER BY id; SELECT CONCAT(HEX(instance_id),':',count,':',slot) FROM local_item_assets ORDER BY instance_id; SELECT CONCAT(character_id,':',HEX(receipts_json)) FROM local_character_receipts ORDER BY character_id; SELECT CONCAT(character_id,':',append_no,':',HEX(receipts_json)) FROM local_character_receipt_appends ORDER BY character_id,append_no; SELECT CONCAT(name,':',`next`) FROM local_asset_sequences ORDER BY name";
            await using var reader=await command.ExecuteReaderAsync(Token);var facts=new List<string>();do{while(await reader.ReadAsync(Token))facts.Add(reader.IsDBNull(0)?"NULL":reader.GetValue(0) is byte[] raw?Convert.ToHexString(raw):reader.GetString(0));}while(await reader.NextResultAsync(Token));return string.Join('\n',facts);
        }
        public async ValueTask DisposeAsync(){foreach(var player in players)await player.Session.DisposeAsync();await world.DisposeAsync();try{await lease.DisposeAsync();}finally{try{await database.DisposeAsync();}finally{deadline.Dispose();}}}
    }
    private sealed record Player(GameSession Session,ushort Channel)
    {
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()!;
        public LocalPartyIdentity Identity=>LocalPartyIdentity.CaptureSelection(Session,Channel)!;
        public Task Publish(params IModuleState[] states)=>Session.SubmitAsync(new Publish(states.ToImmutableArray()));
    }
    private sealed record Publish(ImmutableArray<IModuleState> StateChanges) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    private sealed class Publisher : ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>ValueTask.FromResult(new CommandEffect("IsolatedSqlSeed",new Published(((Publish)command).StateChanges)));}
    private sealed class RewardSource : ILocalBlackExileRewardCatalog
    {
        public int Draws;public static LocalAssetGrant Ordinary {get;}=new(new(500,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('C',64))
            {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None},3,new(0,0),new byte[119].ToImmutableArray(),[]);
        public static LocalSpecialAssetGrant Special {get;}=LocalGiftSpecialRewards.Pet(new(600,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,new('D',64)),DateTimeOffset.UtcNow,"SQL宠物");
        public ImmutableArray<LocalBlackExileRewardPrepared> Prepared=>[];public LocalBlackExileRewardPrepared? Get(uint id)=>null;
        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon,int stage,Func<uint,uint> random,DateTimeOffset now)=>Create(dungeon.Id,dungeon.Difficulty,stage);
        public LocalBlackExileRewardPlan Plan(uint id,int stage,Func<uint,uint> random,DateTimeOffset now)=>Create(id,id is 100000381 or 100000386 or 100002668?(byte)4:(byte)2,stage);
        private LocalBlackExileRewardPlan Create(uint id,byte difficulty,int stage)
        {Draws++;return new(LocalBlackExileRewardRules.Policy,new('C',64),id,LocalBlackExileRewardRules.CounterDungeon(id),1,1,stage,1,
            [new(0,100,[Ordinary],[Special]){SourceColumns=[100,0,difficulty,10000,0,1]}]){Difficulty=difficulty};}
    }
    private sealed class Quests : ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;}
    private sealed class Progression : ILocalProgressionCatalog
    {public long ThresholdForNext(byte level)=>long.MaxValue;public ushort SkillPointsAtLevel(byte level)=>0;public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats stats)=>stats;}
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>0;}
    private sealed class Towns : ILocalTownRoutes
    {public bool IsRoom(ushort town,ushort area)=>false;public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
     public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;}
    private sealed class Dungeons : ILocalDungeonCatalog
    {public ImmutableArray<uint> Available(int gate,byte level)=>[];public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;}
    private sealed class ManualClock : TimeProvider
    {private long timestamp;public override long TimestampFrequency=>TimeSpan.TicksPerSecond;public override long GetTimestamp()=>timestamp;public void Advance(TimeSpan delta)=>timestamp+=delta.Ticks;}
}
