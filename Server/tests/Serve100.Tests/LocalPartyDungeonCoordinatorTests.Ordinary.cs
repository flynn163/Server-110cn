using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonCoordinatorTests
{
    private static async Task StormWrathParty()
    {
        const uint stone=10327283;
        for(byte difficulty=0;difficulty<=2;difficulty++)
        {
            uint id=100003295u+difficulty;
            await using var f=await Fixture.Create(difficulty==2?4:2);
            var towns=new Towns(difficulty==1?340:350);
            f.Catalog.Definition=f.Catalog.Definition with
            {
                Id=id,MinimumLevel=110,HellDungeon=true,Difficulty=difficulty,SelectableDifficulties=[difficulty],
                ResourceHash=new('A',64),EntryFatigueCost=6,RoomFatigueCost=0,DisableClearReward=true,
                MaterialEntryCost=new(stone,30,"金绿柱石","风暴逆鳞（普通）",[],[10334795u]),
                Client110FameByDifficulty=[0,25407,30998]
            };
            async Task Give(Player player,uint count)
            {
                var seed=f.Store.Accounts[player.Account.Account];
                var item=new LocalItemAsset(Guid.NewGuid(),WisdomTemplate(stone),count,0,121,new(0,0),new byte[119].ToImmutableArray(),[]);
                var assets=seed.Assets with {Items=[item]};
                f.Store.Accounts[player.Account.Account]=seed with {Assets=assets};
                await player.Publish(assets);
            }
            var last=f.Players[^1];
            foreach(var player in f.Players)
            {
                await player.Change(c=>c with {Level=110},f.Store);
                await Give(player,player==last?29u:31u);
            }
            uint fame=0;
            var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,towns,f.Catalog,
                peerReady:_=>true,client110Fame:(_,c,_)=>c.Id==last.Identity.Character?fame:40000u,
                guildEventPlannerFactory:(store,_)=>new LocalDungeonExecutor(f.Store,towns,f.Catalog,new FoundationExecutor(),store,clientDelegatedCombat:true));
            var opened=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
            Check.True(opened.Accepted,opened.Reason??"Missing Storm Wrath selector");
            Check.True(coordinator.For(f.Leader)!.Run.Permissions.Contains(id));
            var enter=new LocalDungeonEnterCommand(id,true,0){Difficulty=difficulty};
            if(difficulty>0)
            {
                var low=await coordinator.ExecuteAsync(f.Leader,enter);
                Check.True(!low.Accepted);
                Check.Equal(LocalDungeonRejection.Client110FameUnavailable,((LocalDungeonOutcome)low.Members.Single().Outcome).Rejection);
                fame=30998;
            }
            var shortfall=await coordinator.ExecuteAsync(f.Leader,enter);
            Check.True(!shortfall.Accepted);
            Check.Equal(LocalDungeonRejection.WisdomTicketUnavailable,((LocalDungeonOutcome)shortfall.Members.Single().Outcome).Rejection);
            Check.Equal(0,f.Store.Commits);
            await Give(last,31);
            var entry=await coordinator.ExecuteAsync(f.Leader,enter);
            Check.True(entry.Accepted,entry.Reason??"Storm Wrath entry failed");
            Check.Equal(1,f.Store.Commits);
            foreach(var player in f.Players)
            {
                Check.Equal(1u,f.Store.Accounts[player.Account.Account].Assets.Items.Single().Count);
                Check.Equal(150,player.Account.Selected!.Gameplay.Progression.Fatigue);
                var loaded=await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand());
                Check.True(loaded.Accepted,loaded.Reason??"Storm Wrath loading failed");
            }
            var run=coordinator.For(f.Leader)!.Run;
            Check.True(LocalOperationHopeAdmission.IsOrdinaryPartyRun(run));
            Check.Equal(LocalDungeonPhase.Ready,run.Phase);
            Check.Equal(difficulty,run.Definition!.Difficulty);
        }
    }

    private static async Task RejectCoordinateDrift()
    {
        await using var fixture=await Fixture.Create(2);
        Check.True((await fixture.Enter()).Accepted);
        var peer=fixture.Players[1];
        var original=peer.Session.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(1,original.Visited.Count);
        var commits=fixture.Store.Commits;
        await peer.Publish(original with {Visited=ImmutableHashSet.Create<(byte X,byte Y)>((252,251))});
        var invalid=await fixture.Coordinator.ExecuteAsync(peer.Identity,new LocalDungeonLoadedCommand());
        Check.True(!invalid.Accepted,"Mismatched room coordinates must not release the loading barrier");
        Check.Equal(0,fixture.Coordinator.For(fixture.Leader)!.Loaded.Count);
        Check.Equal(commits,fixture.Store.Commits);
        await peer.Publish(original);
        Check.True((await fixture.Coordinator.ExecuteAsync(peer.Identity,new LocalDungeonLoadedCommand())).Accepted);
    }

    private static async Task OrdinaryCombat(int members,bool departure=false,bool concurrent=false,ushort opcode=42,ushort last=0,bool raceReports=false,bool rollback=false,
        LocalPartyWorld? world=null,int idOffset=0,Func<Task>? rendezvous=null,Action<double>? observe=null,bool grandine=false,bool storm=false)
    {
        await using var f=await Fixture.Create(members,world:world,idOffset:idOffset);
        if(rendezvous is not null)await rendezvous();
        if(departure)
        {
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
                "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed",
                "cast_speed","hit_recovery","jump_power","weight"];
            foreach(var player in f.Players)await player.Change(c=>c with
                {Stats=new(keys.ToImmutableDictionary(key=>key,key=>key is "hp_max" or "mp_max"?100L:1L))},f.Store);
        }
        var rooms=f.Catalog.Definition.Rooms.Select(r=>r with {Monsters=r.Monsters.Select(m=>m with {BlocksRoom=true}).ToImmutableArray()}).ToImmutableArray();
        if(grandine)rooms=rooms.SetItem(0,rooms[0] with {MapId=42002});
        uint dungeon=storm?100003297u:grandine?104u:42u;
        var towns=new Towns(storm?350:grandine?19:1);
        f.Catalog.Definition=f.Catalog.Definition with {Id=dungeon,HellDungeon=grandine||storm,DisableClearReward=storm,ResourceHash=new('A',64),Start=rooms[0],Rooms=rooms};
        var quests=new LocalGuildPartyDungeonTests.Quests();
        ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
        {
            ICommandExecutor executor=new LocalDungeonExecutor(f.Store,towns,f.Catalog,new FoundationExecutor(),assets,quests,true);
            executor=new LocalDungeonCombatExecutor(assets,quests,new LocalGuildPartyDungeonTests.Progression(),
                new LocalGuildPartyDungeonTests.Experience(),executor,true,new LocalGuildPartyDungeonTests.Drops(),
                enableServerQuestDropRolls:false,nativeDropOnly:true);
            executor=new LocalDungeonPickupExecutor(assets,executor);
            executor=new LocalRevivalExecutor(assets,executor);
            return new LocalDungeonSettlementExecutor(f.Store,assets,executor);
        }
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,towns,f.Catalog,quests,
            peerReady:_=>true,guildEventPlannerFactory:Planner);
        async Task Call(LocalPartyIdentity who,SessionCommand command)
        {
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            var result=await coordinator.ExecuteAsync(who,command);
            observe?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Check.True(result.Accepted,result.Reason??result.Status);
        }
        await Call(f.Leader,new LocalDungeonSelectCommand(0));
        Check.True(!(await coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonSelectionReturnCommand())).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonReturnCommand())).Accepted);
        await Call(f.Leader,new LocalDungeonEnterCommand(dungeon,true,0));
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectionReturnCommand())).Accepted);
        foreach(var player in f.Players)await Call(player.Identity,new LocalDungeonLoadedCommand());
        var run=coordinator.For(f.Leader)!.Run;
        var follower=f.Players[1].Identity;
        if(grandine)
        {
            Check.Equal(19,run.Gate);
            Check.True(LocalOperationHopeAdmission.IsOrdinaryPartyRun(run));
        }
        var death=LocalGuildPartyDungeonTests.Death(run.ActorFirst,follower.Character);
        var sharedModule=new LocalGuildDungeonModule(coordinator,new LocalGuildPartyDungeonTests.Store(f.Store),new LocalGuildPartyDungeonTests.Catalog(),quests);
        var handlers=sharedModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes([],quests))).ToDictionary(pair=>pair.Key.Opcode,pair=>pair.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(follower.Session,(bytes,_)=>{frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=follower.Channel};
        async Task<WirePacket> Refuse(ushort opcode,byte[] body)
        {
            frames.Clear();int writes=f.Store.Commits;
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,77,body);
            var result=await handlers[opcode].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            Check.Equal("LocalOrdinaryPartyRejected",result.Outcome);
            Check.Equal(writes,f.Store.Commits);
            Check.Equal(1,frames.Count);
            Check.Equal((byte)1,frames[0].Class);Check.Equal(opcode,frames[0].Opcode);Check.Equal((ushort)77,frames[0].Sequence);
            return frames[0];
        }
        var refusedDeath=await Refuse(39,LocalGuildPartyDungeonTests.Death(run.ActorFirst,65534).CompleteBody.ToArray());
        Check.Equal(3,refusedDeath.Body.Length);Check.Equal((byte)0,refusedDeath.Body[0]);
        Check.Equal(run.ActorFirst,BinaryPrimitives.ReadUInt16LittleEndian(refusedDeath.Body.AsSpan(1)));
        var refusedCard=await Refuse(71,[1,1]);
        byte[] emptyCard=new byte[35];for(int i=0;i<8;i++){emptyCard[3+i*4]=255;emptyCard[4+i*4]=255;}
        Check.True(refusedCard.Body.AsSpan().SequenceEqual(emptyCard));
        Check.True((await Refuse(72,[2,0,1])).Body.AsSpan().SequenceEqual(new byte[]{0,4,0,0}));
        var original=f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!;
        foreach(var divergent in new[]{original.Definition! with {Difficulty=1},original.Definition! with {ResourceVariant=1},
            original.Definition! with {ChallengeStage=1},original.Definition! with {ExperienceMultiplier=2}})
        {
            int before=f.Store.Commits;
            await f.Players[1].Publish(original with {Definition=divergent});
            Check.True(!(await coordinator.ExecuteAsync(follower,death)).Accepted);
            Check.Equal(before,f.Store.Commits);
        }
        await f.Players[1].Publish(original);
        Check.True(!(await coordinator.ExecuteAsync(follower,LocalGuildPartyDungeonTests.Death(run.ActorFirst,65534))).Accepted);
        if(rollback)
        {
            int writes=f.Store.Commits;
            f.Store.CommitError=new LocalEntryPersistenceException("TestRollback",new IOException("death rollback"));
            var rejected=await coordinator.ExecuteAsync(follower,death);
            Check.False(rejected.Accepted);
            Check.Equal(writes,f.Store.Commits);
            Check.True(ReferenceEquals(run,coordinator.For(f.Leader)!.Run));
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.IsEmpty));
            f.Store.CommitError=null;
        }
        if(raceReports)
        {
            int writes=f.Store.Commits;
            await Task.WhenAll(f.Players.Select(p=>Call(p.Identity,death)));
            Check.Equal(writes+1,f.Store.Commits);
        }
        else await Call(follower,death);
        var shared=coordinator.For(f.Leader)!.Run;
        Check.True(!run.DeadActors.Contains(run.ActorFirst),"Prior room snapshots must remain immutable");
        foreach(var member in f.Players)
        {
            var view=member.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(ReferenceEquals(shared.DeadActors,view.DeadActors),"A kill must publish one shared death set");
            Check.True(ReferenceEquals(shared.ClearedRooms,view.ClearedRooms),"Room completion must be shared");
        }
        int commits=f.Store.Commits;
        await Call(f.Leader,death);
        Check.Equal(commits,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(run.ActorFirst)));
        uint ground=LocalDungeonDropRules.ObjectKey(run.ActorFirst,0);
        byte[] pickup=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickup,ground);
        await Call(follower,new LocalDungeonPickupCommand(ground,pickup.ToImmutableArray()));
        Check.Equal(5L,f.Players[1].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0L,f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        var active=f.Players.ToList();
        var captain=f.Leader;
        bool disconnect=departure&&members==2;
        await using var host=new LocalPartyDungeonHost(f.World,coordinator);
        var parties=new LocalPartyModule(f.World,host);
        var packets=active.ToDictionary(p=>p.Session.Id,_=>new List<WirePacket>());
        RouteContext[] peers=[];
        peers=active.Select(p=>new RouteContext(p.Session,(bytes,_)=>{
            packets[p.Session.Id].Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask)
        {
            ChannelId=p.Identity.Channel,OnlinePeers=()=>peers,TrySendBatch=(batch,current)=>
            {
                if(current())packets[p.Session.Id].AddRange(batch.Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient)));
                return true;
            }
        }).ToArray();
        if(disconnect)
        {
            await Call(captain,new LocalDungeonMoveCommand(1,0));
            await Call(follower,new LocalDungeonLoadedCommand());
        }
        if(concurrent)
        {
            // Both capture the original roster before either can publish. The second must re-reserve the survivors.
            var hold=await f.World.Owner.ReserveAsync();
            var exits=new[]{active[0],active[^1]}.Select(player=>coordinator.ExecuteAsync(player.Identity,new LocalDungeonReturnCommand())).ToArray();
            await hold.DisposeAsync();
            var closed=await Task.WhenAll(exits);
            Check.True(closed.All(r=>r.Status=="MemberDeparted"));
            active.RemoveAt(active.Count-1);active.RemoveAt(0);captain=active[0].Identity;
            Check.Equal(2,coordinator.For(captain)!.Roster.Members.Length);
            Check.True(coordinator.For(captain)!.Roster==f.World.For(captain));
        }
        else if(departure)
        {
            var leaving=disconnect?active[0]:active[^1];
            var originalId=leaving.Identity;
            var source=peers.Single(p=>p.Session==leaving.Session);
            if(disconnect){leaving.Session.Cancel();await parties.ClosedAsync(source,default);}
            else
            {
                if(opcode==14)
                {
                    var invalid=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,14,91,[0]);
                    foreach(var peer in new[]{source,peers[0]})
                    {
                        var denied=await parties.HandleAsync(PacketCodec.Decode(invalid,TransportKind.Game,PacketDirection.ClientToServer),null,peer,default);
                        Check.Equal("LocalPartyDungeonRejected",denied.Outcome);
                    }
                    source=peers[0];
                }
                byte leaveSlot=coordinator.For(follower)!.Roster.Members.Single(m=>m.Identity==originalId).Slot;
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,92,opcode switch {13=>new byte[4],14=>[leaveSlot],_=>[]});
                var reply=await parties.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),null,source,default);
                Check.Equal("LocalPartyDungeonMemberDeparted",reply.Outcome);
                if(opcode is 13 or 14)
                    Check.True(packets[source.Session.Id].Any(p=>p.Class==1&&p.Opcode==opcode&&p.Sequence==92&&p.Body.SequenceEqual(new byte[]{1})));
                Check.Equal(LocalDungeonPhase.Idle,leaving.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            active.Remove(leaving);
            captain=active[0].Identity;
            var cohort=coordinator.For(captain)!;
            Check.Equal(captain.Session.Id,cohort.Roster.Leader);
            Check.Equal(members-1,cohort.Roster.Members.Length);
            Check.Equal((byte)members,cohort.Run.PartyMemberCount);
            Check.True(!cohort.Run.PartyCombatMembers.Contains(originalId.Character));
            Check.True(coordinator.ForSession(leaving.Session.Id) is null);
            foreach(var player in active)
            {
                var received=packets[player.Session.Id];
                Check.True(received.Any(p=>p.Class==0&&p.Opcode==26));
                if(disconnect)
                {
                    Check.True(received.Any(p=>p.Class==0&&p.Opcode==30));
                    Check.True(!received.Any(p=>p.Class==1&&p.Opcode==37));
                }
            }
            Check.Equal(LocalDungeonPhase.Ready,cohort.Run.Phase);
        }
        if(!disconnect)
        {
            await Call(captain,new LocalDungeonMoveCommand(1,0));
            foreach(var player in active)await Call(player.Identity,new LocalDungeonLoadedCommand());
        }
        run=coordinator.For(captain)!.Run;
        ushort boss=LocalDungeonNavigation.ActorBase(run);
        async Task EarlyScore(LocalPartyIdentity reporter,bool optional)
        {
            byte[] score=new byte[(optional?46:42)+7*members];
            score[3]=(byte)members;score[10]=90;
            int writes=f.Store.Commits;
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,46,84,score);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            var source=peers.Single(p=>p.Session==reporter.Session) with {Client110Bridge=true};
            var sent=packets.Values.Sum(batch=>batch.Count);
            var reply=await handlers[46].HandleAsync(packet,source,default);
            Check.Equal("LocalOrdinaryPartyEarlyScore",reply.Outcome);
            Check.Equal(sent,packets.Values.Sum(batch=>batch.Count));
            Check.Equal(writes,f.Store.Commits);
            Check.True(active.All(p=>p.Session.Snapshot.Get<LocalDungeonSettlementState>() is not {ResultSent:true}));
        }
        if(storm)await EarlyScore(captain,true);
        await Call(follower,LocalGuildPartyDungeonTests.Death(boss,follower.Character));
        Check.True(active.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared));
        if(storm)await EarlyScore(follower,false);
        byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,follower.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),boss);
        await Call(follower,new LocalDungeonBossConfirmationCommand(boss,follower.Character,confirmation.ToImmutableArray()));
        byte[] resultBody=new byte[42];resultBody[10]=5;
        var finish=new LocalDungeonPlayResultCommand(5,resultBody.ToImmutableArray());
        if(rollback)
        {
            int writes=f.Store.Commits;
            f.Store.CommitError=new LocalEntryPersistenceException("TestRollback",new IOException("settlement rollback"));
            Check.False((await coordinator.ExecuteAsync(follower,finish)).Accepted);
            var frozen=coordinator.For(captain)!.PendingGuildEvent;
            Check.True(frozen is not null);
            f.Store.CommitError=null;
            byte[] different=resultBody.ToArray();
            different[10]=6;
            Check.False((await coordinator.ExecuteAsync(captain,new LocalDungeonPlayResultCommand(6,different.ToImmutableArray()))).Accepted);
            Check.True(ReferenceEquals(frozen,coordinator.For(captain)!.PendingGuildEvent));
            Check.Equal(writes,f.Store.Commits);
        }
        if(raceReports)
        {
            int writes=f.Store.Commits;
            await Task.WhenAll(active.Select(p=>Call(p.Identity,finish)));
            Check.Equal(writes+1,f.Store.Commits);
        }
        else await Call(follower,finish);
        commits=f.Store.Commits;
        await Call(captain,new LocalDungeonPlayResultCommand(5,resultBody.ToImmutableArray()));
        Check.Equal(commits,f.Store.Commits);
        if(storm)
        {
            foreach(var player in active)
            {
                var snapshot=player.Session.Snapshot;
                Check.True(snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true});
                Check.True(snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(snapshot.Get<LocalDungeonState>()!)));
            }
            return;
        }
        foreach(var player in active)
        {
            byte slot=coordinator.For(player.Identity)!.Roster.Members.Single(m=>m.Identity==player.Identity).Slot;
            await Call(player.Identity,new LocalDungeonCardLayoutCommand());
            await Call(player.Identity,new LocalDungeonFreeCardCommand(slot,false,[0,slot]));
            int claimed=f.Store.Commits;
            await Call(player.Identity,new LocalDungeonFreeCardCommand(slot,false,[0,slot]));
            Check.Equal(claimed,f.Store.Commits);
        }
        if(last!=0)
        {
            Check.Equal(1,active.Count);
            var source=peers.Single(p=>p.Session==captain.Session);
            packets[captain.Session.Id].Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,last,93,last==13?new byte[4]:[]);
            var reply=await parties.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),null,source,default);
            Check.Equal(last==13?"LocalPartyDungeonMemberDeparted":"LocalPartyDungeonClosed",reply.Outcome);
            if(last==13)
            {
                Check.True(f.World.For(captain) is null);
                Check.True(packets[captain.Session.Id].Any(p=>p.Class==1&&p.Opcode==13&&p.Sequence==93));
                Check.True(packets[captain.Session.Id].Any(p=>p.Class==0&&p.Opcode==9));
            }
            else Check.Equal(1,f.World.For(captain)!.Members.Length);
        }
        else await Call(captain,new LocalDungeonSettlementExitCommand(1,2,[1,2]));
        Check.True(coordinator.For(captain) is null);
        Check.True(active.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
    }
}
