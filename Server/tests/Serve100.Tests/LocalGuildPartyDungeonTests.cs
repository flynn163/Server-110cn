using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using System.Diagnostics;
using System.Text.Json;
using System.Collections.Concurrent;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildPartyDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild party complete same-guild admission death movement boss settlement grants purification and replay",()=>Flow());
        yield return("Guild surviving member clears and settles the dungeon with a defeated teammate",()=>Flow(defeatedFollower:true));
        yield return("Guild party clear rollback preserves all members gifts and purification before exact retry",()=>Flow(1));
        yield return("Guild party clear unknown commit preserves original exception and retires every owner",()=>Flow(2));
        yield return("Guild party mixed-guild members cannot enter or consume another guild progress",MixedGuild);
        yield return("Guild party due death expiry atomically returns every member without coin debit or stale cohort",()=>DeathReturn(false));
        yield return("Guild party late native C41 atomically returns every member without inventing revival",()=>DeathReturn(true));
        yield return("Guild shared host death clock uses the cohort owner and projects return to every original member",()=>DeathReturn(false,true));
        yield return("Guild shared Battle Pass proof binds immutable member attribution and rejects outsider ordinary and cross-guild sources",BattlePassScope);
    }
    private static async Task Flow(int failure=0,bool defeatedFollower=false)
    {
        await using var fixture=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);var store=new Store(fixture.Store);var catalog=new Catalog();
        foreach(var player in fixture.Players)await player.Change(c=>c with {Town=8,Area=2,Gameplay=c.Gameplay with{Guild=new(7,"Guild",1,1)}},fixture.Store);
        store.Guild=new(7,"Guild",1,fixture.Players.Select(p=>new LocalGuildMember(p.Identity.Character,p.Account.Selected!.Name,0,0,100,1)).ToImmutableArray());
        var coordinator=Coordinator(fixture,store,catalog);
        async Task<LocalPartyDungeonResult> Call(LocalPartyIdentity who,SessionCommand command)
        {var result=await coordinator.ExecuteAsync(who,command);Check.True(result.Accepted,result.Reason??result.Status);return result;}
        await Call(fixture.Leader,new LocalDungeonSelectCommand(0));
        await Call(fixture.Leader,new LocalDungeonEnterCommand(8500,true,0){Difficulty=2});
        Check.Equal(1,store.Commits);Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.GuildParty is not null));
        foreach(var p in fixture.Players)await Call(p.Identity,new LocalDungeonLoadedCommand());
        await LocalPartyDungeonPersonalActionsTests.Verify(fixture.Players[0].Session);
        var run=fixture.Players[0].Session.Snapshot.Get<LocalDungeonState>()!;
        if(failure==0&&!defeatedFollower)
        {
            var peer=fixture.Players[1];
            var before=peer.Session.Snapshot.Get<LocalDungeonState>()!;
            int writes=store.Commits;
            var room=before.Room!;
            // Reused maps have the same map id, but do not identify the same room.
            foreach(var stale in new[]
            {
                before with {Room=room with {X=(byte)(room.X^1)}},
                before with {Visited=before.Visited.Add((254,254))},
                before with {InitializedLayers=before.InitializedLayers.Add((254,254))}
            })
            {
                await peer.Publish(stale);
                var attempt=await coordinator.ExecuteAsync(peer.Identity,Death(run.ActorFirst,fixture.Leader.Character));
                Check.False(attempt.Accepted,"A guild member in a different room or layer must not claim a shared death");
                Check.Equal(writes,store.Commits);
                Check.True(coordinator.For(fixture.Leader)!.Run.DeadActors.IsEmpty);
            }
            await peer.Publish(before);
        }
        await Call(fixture.Players[1].Identity,Death(run.ActorFirst,fixture.Leader.Character));
        Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(run.ActorFirst)));
        // The other real member reports the same kill with its own native C39
        // owner/body; the first permanent receipt must replay instead of
        // blocking the shared room's drops.
        await Call(fixture.Leader,Death(run.ActorFirst,fixture.Players[1].Identity.Character));
        Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(run.ActorFirst)));
        uint ground=LocalDungeonDropRules.ObjectKey(run.ActorFirst,0);var pickupBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,ground);
        await Call(fixture.Leader,new LocalDungeonPickupCommand(ground,pickupBody.ToImmutableArray()));
        Check.Equal(5L,fixture.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        int pickupCommits=store.Commits;await Call(fixture.Leader,new LocalDungeonPickupCommand(ground,pickupBody.ToImmutableArray()));
        Check.Equal(pickupCommits,store.Commits);Check.Equal(5L,fixture.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        if(defeatedFollower)await Call(fixture.Players[1].Identity,new LocalPlayerDeathCommand(1,1,fixture.Players[1].Identity.Character));
        await Call(fixture.Leader,new LocalDungeonMoveCommand(1,0));
        foreach(var p in fixture.Players)await Call(p.Identity,new LocalDungeonLoadedCommand());
        run=fixture.Players[0].Session.Snapshot.Get<LocalDungeonState>()!;ushort boss=LocalDungeonNavigation.ActorBase(run);
        await Call(fixture.Leader,Death(boss,fixture.Leader.Character));
        Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared));
        var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,fixture.Leader.Character);BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),boss);
        await Call(fixture.Leader,new LocalDungeonBossConfirmationCommand(boss,fixture.Leader.Character,confirmation.ToImmutableArray()));
        var body=new byte[42];body[10]=5;
        if(failure!=0)
        {
            var error=failure==1?(Exception)new LocalEntryPersistenceException("GuildPartyKnownRollback",new IOException("test")):new IOException("GuildPartyUnknownCommit");
            store.CommitError=error;
            if(failure==1)
            {
                var rejected=await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonPlayResultCommand(5,body.ToImmutableArray()));
                Check.True(!rejected.Accepted);Check.Equal(0U,store.Progress.GuildPoints);Check.True(store.Progress.DungeonGauges.IsEmpty);
                Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.IsEmpty));store.CommitError=null;
            }
            else
            {
                try{await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonPlayResultCommand(5,body.ToImmutableArray()));throw new InvalidOperationException("Unknown commit was lost");}
                catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
                Check.True(fixture.Players.All(p=>!p.Session.Snapshot.Active&&p.Session.UncertainCommit?.Cause==error));return;
            }
        }
        await Call(fixture.Leader,new LocalDungeonPlayResultCommand(5,body.ToImmutableArray()));
        Check.Equal(300U,store.Progress.DungeonGauges[8500]);Check.Equal(20U,store.Progress.GuildPoints);Check.Equal(1L,store.Progress.Revision);
        foreach(var p in fixture.Players)
        {
            Check.Equal(20U,store.Progress.Members[p.Identity.Character].MonthlyContribution);
            var assets=p.Session.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(1U,assets.Items.Single(i=>i.Template.TemplateId==500).Count);
            Check.True(assets.Items.All(i=>i.InstanceId!=Guid.Empty));
        }
        int commits=store.Commits;await Call(fixture.Players[1].Identity,new LocalDungeonPlayResultCommand(5,body.ToImmutableArray()));
        Check.Equal(commits,store.Commits);Check.Equal(300U,store.Progress.DungeonGauges[8500]);
        Check.True(!(await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonPickupCommand(999,ImmutableArray.Create(new byte[20])))).Accepted);
        foreach(var p in fixture.Players)
        {await Call(p.Identity,new LocalDungeonCardLayoutCommand());await Call(p.Identity,new LocalDungeonFreeCardCommand(0,false,[0,0]));}
        await Call(fixture.Leader,new LocalDungeonSettlementExitCommand(1,2,[1,2]));
        Check.True(coordinator.For(fixture.Leader) is null);Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
    }
    private static async Task MixedGuild()
    {
        await using var fixture=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);var store=new Store(fixture.Store);var catalog=new Catalog();
        foreach(var player in fixture.Players)await player.Change(c=>c with {Town=8,Area=2,Gameplay=c.Gameplay with{Guild=new(player.Identity.Character==1?7U:8U,"Guild",1,1)}},fixture.Store);
        store.Guild=new(7,"Guild",1,fixture.Players.Select(p=>new LocalGuildMember(p.Identity.Character,p.Account.Selected!.Name,0,0,100,1)).ToImmutableArray());
        var coordinator=Coordinator(fixture,store,catalog);
        var selected=await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonSelectCommand(0));
        if(selected.Accepted)Check.True(!(await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonEnterCommand(8500,true,0){Difficulty=2})).Accepted);
        Check.Equal(0,store.Commits);
    }
    private static async Task DeathReturn(bool lateCoin,bool clock=false)
    {
        await using var fixture=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);var store=new Store(fixture.Store);var catalog=new Catalog();
        if(clock)
            foreach(var player in fixture.Players)await player.Change(c=>c with{Stats=new(c.Stats.Values.SetItems(new[]{"strength","vitality","intelligence","spirit",
                "fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed",
                "attack_speed","cast_speed","hit_recovery","jump_power","weight"}.Select(key=>new KeyValuePair<string,long>(key,key=="inventory_limit"?100000:1))))},fixture.Store);
        foreach(var player in fixture.Players)await player.Change(c=>c with {Town=8,Area=2,Gameplay=c.Gameplay with{Guild=new(7,"Guild",1,1)}},fixture.Store);
        store.Guild=new(7,"Guild",1,fixture.Players.Select(p=>new LocalGuildMember(p.Identity.Character,p.Account.Selected!.Name,0,0,100,1)).ToImmutableArray());
        var coordinator=Coordinator(fixture,store,catalog);Check.True((await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        Check.True((await coordinator.ExecuteAsync(fixture.Leader,new LocalDungeonEnterCommand(8500,true,0){Difficulty=2})).Accepted);
        foreach(var player in fixture.Players)Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        var victim=fixture.Players[0];var living=fixture.Players[1];
        Check.True((await coordinator.ExecuteAsync(victim.Identity,new LocalPlayerDeathCommand(1,1,victim.Identity.Character))).Accepted);
        var run=victim.Session.Snapshot.Get<LocalDungeonState>()!;Check.Equal(0U,victim.Account.Selected!.Gameplay.Progression.Hp);
        Check.True((await coordinator.ExecuteAsync(victim.Identity,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle))).Accepted);
        Check.True(coordinator.For(fixture.Leader) is not null);
        await victim.Publish(run with{Death=run.Death! with{Started=Stopwatch.GetTimestamp()-Stopwatch.Frequency*60}});
        Check.True((await coordinator.ExecuteAsync(victim.Identity,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle))).Accepted);
        Check.True(coordinator.For(fixture.Leader) is not null,"An expired player with a living teammate must remain in the room");
        Check.True(!(await coordinator.ExecuteAsync(victim.Identity,new LocalCoinRevivalCommand(victim.Identity.Character))).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(victim.Identity,new LocalDungeonReturnCommand())).Accepted);
        Check.True((await coordinator.ExecuteAsync(living.Identity,Death(run.ActorFirst,living.Identity.Character))).Accepted);
        var moved=await coordinator.ExecuteAsync(living.Identity,new LocalDungeonMoveCommand(1,0));Check.True(moved.Accepted,moved.Reason??moved.Status);
        Check.True(coordinator.For(fixture.Leader)!.Run.Death is null);
        foreach(var player in fixture.Players)Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        Check.True(victim.Session.Snapshot.Get<LocalDungeonState>() is {Room.X:1,Death:not null});
        Check.True((await coordinator.ExecuteAsync(living.Identity,new LocalPlayerDeathCommand(1,1,living.Identity.Character))).Accepted);
        Check.True((await coordinator.ExecuteAsync(victim.Identity,new LocalDeathExpiryCommand(run.RunId,run.DeathCycle))).Accepted);
        Check.True(coordinator.For(fixture.Leader) is not null,"Last player's revival window is still open");
        var last=living.Session.Snapshot.Get<LocalDungeonState>()!;
        await living.Publish(last with{Death=last.Death! with{Started=Stopwatch.GetTimestamp()-Stopwatch.Frequency*60}});
        LocalPartyDungeonResult? result=null;
        if(clock)
        {
            var projected=new ConcurrentQueue<Guid>();var diagnostics=new ConcurrentQueue<string>();RouteContext[] contexts=[];
            contexts=fixture.Players.Select(player=>new RouteContext(player.Session,(_,_)=>ValueTask.CompletedTask,
                (name,detail)=>{diagnostics.Enqueue(name+":"+detail);return ValueTask.CompletedTask;})
                {ChannelId=player.Identity.Channel,OnlinePeers=()=>contexts,TrySendBatch=(batch,current)=>
                    {bool allowed=current();diagnostics.Enqueue($"batch:{player.Session.Id}:{batch.Count}:{allowed}");if(!allowed)return false;if(batch.Count>0)projected.Enqueue(player.Session.Id);return true;}}).ToArray();
            var lifecycle=new LocalDeathLifecycle(new ClockInner(),guildDungeons:new LocalGuildDungeonModule(coordinator,store,catalog,new Quests()));
            await lifecycle.OpenedAsync(TransportKind.Game,contexts[0],CancellationToken.None);
            try{await Check.Eventually(()=>coordinator.For(fixture.Leader) is null&&fixture.Players.All(p=>projected.Contains(p.Session.Id)));}
            catch(TimeoutException error){throw new InvalidDataException($"Guild clock states: {string.Join(';',fixture.Players.Select(p=>$"active={p.Session.Snapshot.Active},run={p.Session.Snapshot.Get<LocalDungeonState>()?.Phase},guild={p.Session.Snapshot.Get<LocalDungeonState>()?.GuildParty?.Matches(p.Session.Snapshot.Get<LocalDungeonState>()!)},cohort={coordinator.ForSession(p.Session.Id) is not null}"))}; {string.Join(';',diagnostics)}",error);}
            finally{await lifecycle.ClosedAsync(TransportKind.Game,victim.Session);}
        }
        else
        {
            result=await coordinator.ExecuteAsync(victim.Identity,lateCoin?new LocalCoinRevivalCommand(victim.Identity.Character):new LocalDeathExpiryCommand(run.RunId,run.DeathCycle));
            Check.True(result.Accepted,result.Reason??result.Status);Check.Equal(2,result.Members.Length);
        }
        Check.True(coordinator.For(fixture.Leader) is null);
        Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
        Check.True(fixture.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Hp==100));
        Check.True(fixture.Players.All(p=>p.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin==0));
        if(result is not null)Check.True(result.Members.All(m=>m.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned}));
    }
    private sealed class ClockInner:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private static Task BattlePassScope()
    {
        var owner=Guid.NewGuid();var generation=Guid.NewGuid();var runId=Guid.NewGuid();
        var character=new LocalCharacter(1,0,"GuildProof",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),8,2,0,0,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with{Initialized=true,Guild=new(7,"Guild",1,1),Progression=LocalProgressionState.Empty with{Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(owner,1,1,0,[]);var room=new LocalDungeonRoom(0,0,101,[new(200,100,3)]);
        var definition=new LocalDungeonDefinition(8500,50,0,0,0,room){ResourceHash=new('A',64),BasisLevel=100,Rooms=[room]};
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,37,[],definition)
            {RunId=runId,SharedPartyGeneration=generation,PartyMemberCount=2,GuildParty=new(generation,runId,7,8500,definition.ResourceHash,100,[1,2]),
                InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        ushort actor=LocalDungeonNavigation.ActorBase(run);var nextRun=run with{DeadActors=run.DeadActors.Add(actor),
            ClearedRooms=run.ClearedRooms.Add((0,0)),DungeonCleared=true,ClearElapsedMilliseconds=500};
        var proof=new LocalBattlePassCombatProof(run,nextRun,room,actor,new Quests());string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
        LocalAssetsSnapshot Pending(ushort attributed)
        {
            var report=Death(actor,attributed);var receipt=new LocalRewardReceipt(key,
                LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[0],report,new('B',64),0),
                JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,true,true,[101],500,[0,0,0,0])));
            return before with{Receipts=before.Receipts.Add(key,receipt)};
        }
        var pending=Pending(2);Check.Equal(3,proof.Events(account,before,pending).Length);
        var materialized=pending with{Revision=1,Receipts=pending.Receipts.SetItem(key,pending.Receipts[key] with{Revision=1})};
        proof.ValidateMaterialized(account,before,materialized);
        Check.Throws<InvalidDataException>(()=>proof.Events(account,before,Pending(99)));
        var outsider=Pending(99);Check.Throws<InvalidDataException>(()=>proof.ValidateMaterialized(account,before,
            outsider with{Revision=1,Receipts=outsider.Receipts.SetItem(key,outsider.Receipts[key] with{Revision=1})}));
        Check.Throws<InvalidDataException>(()=>(proof with{BeforeRun=run with{GuildParty=null},NextRun=nextRun with{GuildParty=null}}).Events(account,before,pending));
        var foreign=character with{Gameplay=character.Gameplay with{Guild=new(8,"Other",1,1)}};
        Check.Throws<InvalidDataException>(()=>proof.Events(account with{Selected=foreign,Characters=[foreign]},before,pending));
        Check.Throws<InvalidDataException>(()=>proof.ValidateMaterialized(account with{Selected=foreign,Characters=[foreign]},before,materialized));
        Check.Throws<InvalidDataException>(()=>(proof with{NextRun=nextRun with{GuildParty=run.GuildParty! with{GuildId=8}}}).Events(account,before,pending));
        return Task.CompletedTask;
    }
    internal static LocalDungeonDeathCommand Death(ushort actor,ushort owner)
    {
        byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=1;body[^1]=0xA5;
        return new(actor,owner,body.ToImmutableArray());
    }
    private static LocalPartyDungeonCoordinator Coordinator(LocalPartyDungeonCoordinatorTests.Fixture f,Store store,Catalog catalog)
    {
        ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
        {
            ICommandExecutor executor=new LocalDungeonExecutor(f.Store,new Towns(),catalog,new FoundationExecutor(),assets,
                clientDelegatedCombat:false,guildStore:guild,guildCatalog:catalog);
            executor=new LocalDungeonCombatExecutor(assets,new Quests(),new Progression(),new Experience(),executor,true,new Drops(),enableServerQuestDropRolls:false,nativeDropOnly:true);
            executor=new LocalDungeonPickupExecutor(assets,executor);
            executor=new LocalRevivalExecutor(assets,executor);
            return new LocalDungeonSettlementExecutor(f.Store,assets,executor,guildStore:guild,guildCatalog:catalog,guildGrowth:new Growth(),guildItems:new Items());
        }
        return new(f.World,f.Store,f.Store,f.Store,new Towns(),catalog,peerReady:_=>true,
            guildEventPlannerFactory:Planner,guildPartyStore:store,guildStore:store,guildCatalog:catalog);
    }
    internal sealed class Catalog:ILocalGuildDungeonCatalog,ILocalDungeonCatalog
    {
        private static readonly LocalDungeonRoom Start=new(0,0,101,[new(200,100,0)]);
        public LocalGuildDungeonResources Resources {get;}=new(new('D',64),8500,[new(8500,10000,150,50,[],[new(100,500,1,20)])],501,1,7,10,10,502,ImmutableDictionary<byte,ushort>.Empty);
        public ImmutableArray<LocalDungeonDefinition> Definitions {get;}=[new(8500,50,0,1,0,Start)
            {ResourceHash=new('A',64),Rooms=[Start,new(1,0,102,[new(201,100,3)])],BasisLevel=100,Difficulty=2,SelectableDifficulties=[2],EntryFatigueCost=0,RoomFatigueCost=0,DisableExperience=true}];
        public ImmutableArray<uint> Available(LocalCharacter c)=>c.Gameplay.Guild is not null?[8500]:[];
        public byte? MinimumEntryLevel(uint id,LocalCharacter c)=>id==8500?(byte)50:null;
        public LocalDungeonDefinition? Get(uint id,LocalCharacter c,byte difficulty,uint seed)=>id==8500&&difficulty==2?Definitions[0]:null;
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==37&&level>=50?[8500]:[];
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter c)=>gate==37?Available(c):[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==37&&id==8500?Definitions[0]:null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter c,uint hint,ImmutableArray<ushort> eligible,byte difficulty,uint seed,ushort stage)
            =>gate==37&&stage==0?Get(id,c,difficulty,seed):null;
    }
    internal sealed class Store(LocalPartyDungeonCoordinatorTests.MemoryStore memory):ILocalGuildDungeonStore,ILocalGuildPartyDungeonStore
    {
        public LocalGuildSnapshot Guild=null!;public LocalGuildProgressState Progress=LocalGuildProgressState.Empty(7);public int Commits;public Exception? CommitError;
        public ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot a,CancellationToken t)
            =>ValueTask.FromResult(new LocalGuildDungeonSnapshot(Guild,Progress));
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot a,CancellationToken t)=>ValueTask.FromResult<LocalGuildSnapshot?>(Guild);
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot a,string n,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,string n,LocalGuildDefinition d,CancellationToken t)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,LocalGuildDungeonEntryPlan p,CancellationToken t)=>throw new InvalidOperationException("individual admission write");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,LocalGuildDungeonClearPlan p,CancellationToken t)=>throw new InvalidOperationException("individual clear write");
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan plan,CancellationToken token)
        {
            var progress=LocalGuildPartyDungeonWriteRules.Validate(plan,new(Guild,Progress));
            var members=plan.Members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var assets=m.Assets with{Revision=revision,Items=m.Assets.Items.Select(i=>i.InstanceId==Guid.Empty?i with{InstanceId=Guid.NewGuid()}:i).ToImmutableArray()};
                var grants=LocalAssetMutations.Granted(m.Before,assets);
                assets=LocalReceiptChanges.MapNewReceipts(m.Before,assets,r=>r with{Revision=revision,Grants=LocalReceiptChanges.MaterializedGrants(r,assets,grants)});
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Expected,m.Before,m.Character,assets),assets);
            }).ToImmutableArray();
            return ValueTask.FromResult<IPreparedLocalPartyDungeonWrite>(new Write(this,memory,members,progress));
        }
        private sealed class Write(Store owner,LocalPartyDungeonCoordinatorTests.MemoryStore memory,ImmutableArray<LocalPartyDungeonMemberResult> members,LocalGuildProgressState progress):IPreparedLocalPartyDungeonWrite
        {public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;public void Commit(){if(owner.CommitError is {} error)throw error;foreach(var m in members)memory.Accounts[m.Account.Account]=m;owner.Progress=progress;owner.Commits++;}public void Dispose(){}}
    }
    internal sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==500?new(500,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('C',64)){PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None}:null;}
    internal sealed class Growth:ILocalGuildGrowthCatalog
    {public LocalGuildGrowthDefinition Definition=>new(new('B',64),300,56,[],ImmutableDictionary<uint,LocalGuildGrowthContent>.Empty,[],10,5000,10);}
    internal sealed class Quests:ILocalQuestCatalog
    {public LocalQuestDefinition? Get(ushort id)=>null;public ImmutableArray<LocalQuestDefinition> All=>[];public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;}
    internal sealed class Progression:ILocalProgressionCatalog
    {public long ThresholdForNext(byte l)=>long.MaxValue;public ushort SkillPointsAtLevel(byte l)=>0;public LocalCharacterStats Growth(byte j,byte l,byte g,LocalCharacterStats s)=>s;}
    internal sealed class Experience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint m,uint p,uint t,decimal mul)=>0;}
    internal sealed class Drops:ILocalDungeonDropCatalog
    {public string Hash=>new('F',64);public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState r,ushort a,LocalDungeonMonster m)=>[new(5)];}
    internal sealed class Towns:ILocalTownRoutes
    {public bool IsRoom(ushort t,ushort a)=>false;public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>t==8&&a==2?37:null;}
}
