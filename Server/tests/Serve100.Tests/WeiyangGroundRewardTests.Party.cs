using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private static async Task TwoPlayerLobby()
    {
        await using var party=await LocalPartyDungeonCoordinatorTests.Fixture.Create(0);
        for(int id=1;id<=2;id++)
        {
            var player=await LocalPartyDungeonCoordinatorTests.Player.Create(id,party.Store,69);
            party.Players.Add(player);
            await player.Change(c=>c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
                {Cleared=c.Gameplay.Quests.Cleared.Add(8718,1)}}},party.Store);
            var selected=player.Account with {Phase=LocalEntryPhase.Selected};
            party.Store.Accounts[selected.Account]=party.Store.Accounts[selected.Account] with {Account=selected};
            await player.Publish(selected,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5))
                {SpecialChannelId=69,SelectionGeneration=1});
            Check.True(LocalPartyAuthority.Ready(player.Session.Snapshot),"Qualified Weiyang player cannot form a party in channel 69");
            Check.True(player.Identity is not null,"69 lobby selection has no party identity");
        }
        var leader=party.Players[0];var follower=party.Players[1];
        Check.True((await party.World.InviteAsync(leader.Identity,follower.Identity,1)).Accepted);
        Check.True((await party.World.AnswerAsync(follower.Identity,leader.Identity.Character,true)).Accepted);
        Check.Equal(2,party.World.For(leader.Identity)!.Members.Length);
    }

    private static async Task TwoPlayerRun(bool altar=false,bool revival=false)
    {
        var sessionExecutor=new PartySessionExecutor();
        await using var first=new GameSession(16,sessionExecutor);
        await using var second=new GameSession(16,sessionExecutor);
        var actorTemplate=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        await using var fixture=await LocalPartyDungeonStoreTests.Fixture.Create([first.Id,second.Id],actorTemplate);
        await using var world=new LocalPartyWorld();
        var store=fixture.Store;
        sessionExecutor.Store=store;
        var token=fixture.Token;
        var dungeons=new Dungeon{Party=true,Altar=altar,CommonCount=0,CoinLimit=revival?2:null};
        var runtime=new Runtime{Altar=altar};
        var templates=new Templates();
        var odd=new Odd();
        var ground=new LocalWeiyangGroundRules(dungeons,runtime,odd,templates);
        var drops=new LocalWeiyangDropCatalog(new Inner(),ground);
        var towns=new ChannelTowns();
        var catalog=new ChannelNoDungeons();
        var quests=new EmptyQuests();
        ICommandExecutor Planner(ILocalAssetsStore writes,ILocalGuildDungeonStore guild)
        {
            ICommandExecutor planner=new LocalDungeonExecutor(store,towns,catalog,new FoundationExecutor(),writes,quests,true);
            planner=new LocalDungeonCombatExecutor(writes,quests,new Progression(),new Experience(),planner,true,drops);
            planner=new LocalDungeonPickupExecutor(writes,planner,weiyang:ground);
            return new LocalDungeonSettlementExecutor(store,writes,new LocalRevivalExecutor(writes,planner));
        }
        var coordinator=new LocalPartyDungeonCoordinator(world,store,store,store,towns,catalog,quests,
            guildEventPlannerFactory:Planner,weiyang:new(dungeons,runtime,odd,templates));
        var leader=new LocalPartyDungeonCoordinatorTests.Player(first,69);
        var member=new LocalPartyDungeonCoordinatorTests.Player(second,69);
        LocalPartyDungeonCoordinatorTests.Player[] players=[leader,member];
        Guid ticket=Guid.NewGuid();
        foreach(var player in players)
        {
            var before=fixture.Members.Single(m=>m.Account.OwnerGuid==player.Session.Id).Account;
            using var select=await store.PrepareSaveAsync(before,before with {Phase=LocalEntryPhase.Selected},false,token);
            select.Commit();
            var account=select.Proposed;
            if(player==leader)await SeedPartyCompass(fixture,account.Account,ticket,templates.Get(501)!,
                LocalWeiyangCompassPlanner.Generate(dungeons,501,_=>0).State,stalePosition:!altar&&!revival);
            var assets=await store.ReadAssetsAsync(account,token);
            var profile=account.Selected!.Gameplay;
            var qualified=account.Selected with {Level=100,Gameplay=profile with {Quests=profile.Quests with
                {Cleared=profile.Quests.Cleared.SetItem(8718,1)},Progression=profile.Progression with
                {Hp=100,Fatigue=(ushort)(player==leader?156:0),FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
            using var seed=await store.PrepareGameplayChangeAsync(account,assets,qualified,assets,token);
            seed.Commit();
            var endpoint=new LocalPartyPeerEndpoint(0x0100007F,0x0100007F,checked((ushort)(24000+qualified.Id)),0,1500);
            await player.Publish(seed.ProposedAccount,seed.ProposedAssets,new LocalPartyPeerState(player.Session.Id,account.Epoch,endpoint,1),
                new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69,SelectionGeneration=1});
        }
        var frames=players.ToDictionary(p=>p.Session.Id,_=>new List<WirePacket>());
        var resultGuards=new List<Func<bool>>();
        RouteContext[] contexts=[];
        var peerLifeGuards=new List<Func<bool>>();
        void Capture(Guid session,byte[] raw)=>frames[session].Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
        contexts=players.Select(p=>new RouteContext(p.Session,(raw,_)=>{Capture(p.Session.Id,raw);return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=69,NativePartyNotices=true,NativeChannelInformation=true,
            AuthenticatedAccount=p.Account.Account,OnlinePeers=()=>contexts,NativePeerKey=p.Identity.Character,
            TrySendBatch=(batch,current)=>
            {
                Check.True(current(),"Shared projection was already stale on delivery");
                foreach(var raw in batch)Capture(p.Session.Id,raw);
                if(batch.Any(raw=>raw[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1))==34))
                    resultGuards.Add(current);
                if(batch.Any(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)
                    is {Class:0,Opcode:32,Sequence:0}))peerLifeGuards.Add(current);
                return true;
            }}).ToArray();
        static WirePacket Request(ushort op,byte[] bytes)=>PacketCodec.Decode(PacketCodec.EncodeGame(
            PacketDirection.ClientToServer,1,op,3,bytes),TransportKind.Game,PacketDirection.ClientToServer);
        var partyModule=new LocalPartyModule(world);
        byte[] invite=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(invite,member.Identity.Character);
        BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(3),1);
        Check.Equal("LocalPartyInvited",(await partyModule.HandleAsync(Request(10,invite),null,contexts[0],token)).Outcome);
        Check.True(frames[second.Id].Any(p=>p.Class==0&&p.Opcode==7));
        var answer=new PacketWriter().U16(leader.Identity.Character).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined",(await partyModule.HandleAsync(Request(11,answer),null,contexts[1],token)).Outcome);
        foreach(var recipient in frames.Values)
        {
            Check.True(recipient.Any(p=>p.Class==0&&p.Opcode==9));
            recipient.Clear();
        }
        Check.Equal(2,world.For(leader.Identity)!.Members.Length);
        foreach(var (sender,slot) in new (int,byte)[]{(0,1),(1,0)})
        {
            var result=await partyModule.HandleAsync(Request(121,[slot]),null,contexts[sender],token);
            Check.Equal("LocalPartyLeaderTransferred",result.Outcome);
            Check.Equal(players[slot].Session.Id,world.For(leader.Identity)!.Leader);
            foreach(var recipient in frames.Values)
            {
                Check.True(recipient.Any(p=>p.Class==0&&p.Opcode==9));
                recipient.Clear();
            }
        }
        LocalDungeonState Run(LocalPartyDungeonCoordinatorTests.Player p)=>p.Session.Snapshot.Get<LocalDungeonState>()!;
        var body=new byte[18];body[13]=2;
        var entry=new LocalWeiyangDungeonCommand(3,2,0,[..body]);
        async Task<LocalPartyDungeonResult> Send(LocalPartyDungeonCoordinatorTests.Player p,SessionCommand command)
        {
            var result=await coordinator.ExecuteAsync(p.Identity,command,token);
            Check.True(result.Accepted,result.Reason??command.GetType().Name);
            return result;
        }
        var unchanged=await fixture.Facts();
        Check.True(!(await coordinator.ExecuteAsync(member.Identity,entry,token)).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(leader.Identity,entry,token)).Accepted);
        Check.Equal(unchanged,await fixture.Facts());
        Check.True(coordinator.For(leader.Identity) is null);
        {
            var assets=await store.ReadAssetsAsync(member.Account,token);
            var character=member.Account.Selected!;
            using var restore=await store.PrepareGameplayChangeAsync(member.Account,assets,character with {Gameplay=character.Gameplay with
                {Progression=character.Gameplay.Progression with {Fatigue=100}}},assets,token);
            restore.Commit();
            await member.Publish(restore.ProposedAccount,restore.ProposedAssets);
        }
        unchanged=await fixture.Facts();
        async Task CheckCompassPositions(string expected)
        {
            await using var db=await fixture.Database.Factory.OpenAsync(token);
            using var read=db.CreateCommand();
            read.CommandText="SELECT COALESCE(GROUP_CONCAT(slot ORDER BY slot),'') FROM local_asset_position_registry WHERE account=@account AND location=48";
            read.Parameters.AddWithValue("@account",leader.Account.Account);
            Check.Equal(expected,Convert.ToString(await read.ExecuteScalarAsync(token)));
        }
        await fixture.Sql($"CREATE TRIGGER refuse_member BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={member.Identity.Character} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='injected party rollback'; END IF; END");
        try
        {
            Check.True(!(await coordinator.ExecuteAsync(leader.Identity,entry,token)).Accepted);
            Check.Equal(unchanged,await fixture.Facts());
            Check.True(coordinator.For(leader.Identity) is null);
        }
        finally{await fixture.Sql("DROP TRIGGER refuse_member");}
        await CheckCompassPositions(!altar&&!revival?"99":"0");
        await using var host=new LocalPartyDungeonHost(world,coordinator);
        var admittedRoute=await host.HandleAsync(Request(1782,body),contexts[0],token);
        Check.True(admittedRoute is not null, "Shared native C1782 fell through to individual entry");
        await CheckCompassPositions("");
        foreach(var p in players)
        {
            var received=frames[p.Session.Id];
            foreach(ushort op in new ushort[]{27,1926,28,29})Check.Equal(1,received.Count(row=>row.Opcode==op));
            Check.Equal(p==leader?1:0,received.Count(row=>row.Opcode==1782&&row.Class==1));
            Check.Equal(p==leader?1:0,received.Count(row=>row.Opcode==14&&row.Class==0));
        }
        var events=new LocalGuildDungeonModule(coordinator,store,new LocalGuildPartyDungeonTests.Catalog(),quests);
        var routes=events.Routes(new ushort[]{39,40,41,43,46,117}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new RejectSoloRoute()))).ToDictionary();
        async Task Dispatch(int sender,ushort op,byte[] data)
        {
            var packet=Request(op,data);
            var result=await routes[packet.Key].HandleAsync(packet,contexts[sender],token);
            Check.True(!result.Outcome.EndsWith("Rejected",StringComparison.Ordinal),result.Detail??result.Outcome);
        }
        var admitted=await fixture.Facts();
        await Send(leader,entry);
        Check.Equal(admitted,await fixture.Facts());
        var run=Run(leader);
        foreach(var p in players)
        {
            var own=Run(p);
            Check.True(run.RunId!=Guid.Empty && own.RunId==run.RunId && own.Seed==run.Seed && own.ActorFirst==run.ActorFirst);
            Check.Equal((byte)2,own.PartyMemberCount);
            Check.Equal(LocalDungeonPhase.Loading,own.Phase);
            var assets=await store.ReadAssetsAsync(p.Account,token);
            Check.True(assets.Items.All(i=>i.Location!=48));
            var entryProof=LocalWeiyangEntryRules.RequireCommitted(p.Account,assets,own);
            Check.Equal(p.Identity.Character,entryProof.Character);
            Check.Equal(ticket,entryProof.Compass.InstanceId);
            Check.Equal((ushort)(p==leader?156:100),p.Account.Selected!.Gameplay.Progression.Fatigue);
        }
        async Task LoadBoth()
        {
            await Send(member,new LocalDungeonLoadedCommand());
            Check.Equal(LocalDungeonPhase.Loading,Run(leader).Phase);
            await Send(leader,new LocalDungeonLoadedCommand());
            foreach(var p in players)Check.Equal(LocalDungeonPhase.Ready,Run(p).Phase);
        }
        await LoadBoth();
        if(revival)
        {
            foreach(var player in players)
            {
                var before=await store.ReadAssetsAsync(player.Account,token);
                var wallet=LocalAssetMutations.PlanChange(player.Account,before,[],[],new(Coin:8-before.Coin));
                using var grant=await store.PrepareGameplayChangeAsync(player.Account,before,player.Account.Selected!,wallet,token);
                grant.Commit();await player.Publish(grant.ProposedAccount,grant.ProposedAssets);
            }
            for(int sender=0;sender<players.Length;sender++)
            {
                var player=players[sender];var peer=players[1-sender];ushort actor=player.Identity.Character;
                byte[] playerDeath=new PacketWriter().U16(100).U16(200).U16(actor).Bytes();
                byte[] revive=new PacketWriter().U16(actor).Bytes();
                foreach(var received in frames.Values)received.Clear();
                await Dispatch(sender,40,playerDeath);
                foreach(var received in frames.Values)
                    Check.Bytes(LocalRevivalPackets.State(actor,false),received.Single(packet=>packet is {Class:0,Opcode:32}).Body);
                foreach(var received in frames.Values)received.Clear();
                await Dispatch(sender,41,revive);
                foreach(var received in frames.Values)
                    Check.Bytes(LocalRevivalPackets.State(actor,true),received.Single(packet=>packet is {Class:0,Opcode:32}).Body);
                Check.True(frames[peer.Session.Id].All(packet=>packet.Opcode is not (14 or 41)));
                Check.True(frames[player.Session.Id].Any(packet=>packet is {Class:1,Opcode:41}));
                Check.Equal(7L,(await store.ReadAssetsAsync(player.Account,token)).Coin);

                var guard=peerLifeGuards.Last();var peerRun=Run(peer);
                Check.True(guard());
                await peer.Publish(LocalDungeonState.Empty);
                Check.True(!guard(),"A peer that left the room must not get an already queued N32.");
                await peer.Publish(peerRun);

                foreach(var received in frames.Values)received.Clear();
                await Dispatch(sender,41,revive);
                Check.True(frames.Values.SelectMany(received=>received).All(packet=>packet.Opcode is not (14 or 32)));
                Check.Equal(7L,(await store.ReadAssetsAsync(player.Account,token)).Coin);
            }
            await Send(leader,new LocalPlayerDeathCommand(100,200,0));
            var facts=await fixture.Facts();
            var refused=await coordinator.ExecuteAsync(leader.Identity,new LocalCoinRevivalCommand(leader.Identity.Character),token);
            Check.True(!refused.Accepted,"two different members must consume the same source budget");
            Check.Equal(facts,await fixture.Facts());
            return;
        }
        await Send(leader,new LocalDungeonMoveCommand(1,0));
        await LoadBoth();
        if(altar)
        {
            var altarTarget=Run(leader).WeiyangEntry!.RunPlan.DynamicSpawns.Single().Room;
            if(altarTarget.Y==1)
            {
                await Send(leader,new LocalDungeonMoveCommand(1,1));
                await LoadBoth();
            }
            ushort altarActor=LocalDungeonNavigation.ActorBase(Run(leader));
            var altarDeath=LocalGuildPartyDungeonTests.Death(altarActor,member.Identity.Character);
            foreach(var received in frames.Values)received.Clear();
            await Dispatch(1,39,altarDeath.CompleteBody.ToArray());
            string afterAltar=await fixture.Facts();
            byte[] altarStats=altarDeath.CompleteBody.ToArray();altarStats[18]=9;altarStats[53]=3;altarStats[^1]^=0x5A;
            await Dispatch(1,39,altarStats);
            var peerAltar=LocalGuildPartyDungeonTests.Death(altarActor,leader.Identity.Character);
            await Dispatch(0,39,peerAltar.CompleteBody.ToArray());
            Check.True(frames.Values.All(list=>list.All(packet=>packet.Opcode!=488)),"Weiyang altar statistics/peer replay emitted N488");
            Check.Equal(afterAltar,await fixture.Facts());
            byte[] forgedAltar=altarStats.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(forgedAltar.AsSpan(4),999);
            Check.True(!(await coordinator.ExecuteAsync(leader.Identity,new LocalDungeonDeathCommand(altarActor,999,forgedAltar.ToImmutableArray()),token)).Accepted);
            if(altarTarget.Y==1)
            {
                await Send(leader,new LocalDungeonMoveCommand(1,0));
                await LoadBoth();
            }
        }
        await Send(leader,new LocalDungeonMoveCommand(2,0));
        await LoadBoth();
        ushort boss=LocalDungeonNavigation.ActorBase(Run(leader));
        var death=LocalGuildPartyDungeonTests.Death(boss,member.Identity.Character);
        foreach(var received in frames.Values)received.Clear();
        await Dispatch(1,39,death.CompleteBody.ToArray());
        string afterDeath=await fixture.Facts();
        byte[] updatedStats=death.CompleteBody.ToArray();updatedStats[18]=11;updatedStats[53]=4;updatedStats[^1]^=0x33;
        await Dispatch(1,39,updatedStats);
        Check.True(frames.Values.All(list=>list.All(packet=>packet.Opcode!=488)),"Weiyang party statistics replay emitted N488");
        Check.Equal(afterDeath,await fixture.Facts());
        await Send(leader,death);
        Check.Equal(afterDeath,await fixture.Facts());
        // A second real party member reports the same kill with its own native
        // C39 owner/body. It is a replay of the first permanent receipt, not a
        // conflict that blocks room/drop projection.
        await Send(leader,LocalGuildPartyDungeonTests.Death(boss,leader.Identity.Character));
        Check.Equal(afterDeath,await fixture.Facts());
        var foreign=Run(leader).GroundDrops.Values.Single(d=>d.MonsterActor==boss).ObjectKey;
        byte[] foreignBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(foreignBody,foreign);
        Check.True(!Run(member).GroundDrops.ContainsKey(foreign));
        var invalidPickup=await coordinator.ExecuteAsync(member.Identity,new LocalDungeonPickupCommand(foreign,[..foreignBody]),token);
        Check.True(!invalidPickup.Accepted);
        Check.Equal(afterDeath,await fixture.Facts());
        var grants=new HashSet<Guid>();
        foreach(var p in players)
        {
            var view=Run(p);
            Check.True(view.DungeonCleared);
            var drop=view.GroundDrops.Values.Single(d=>d.MonsterActor==boss);
            var plan=JsonSerializer.Deserialize<LocalWeiyangDropPlan>(drop.Reward.Weiyang!.Selection)!;
            Check.Equal((byte)2,plan.PartyMemberCount);
            Check.True(plan.Groups.Single(g=>g.Tag=="group single play").Included==false);
            Check.Equal(101U,drop.Reward.Template!.TemplateId);
            var other=p==leader?member:leader;
            var untouched=await store.ReadAssetsAsync(other.Account,token);
            byte[] pickupBody=new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,drop.ObjectKey);
            var pickup=new LocalDungeonPickupCommand(drop.ObjectKey,[..pickupBody]);
            await Dispatch(Array.IndexOf(players,p),43,pickupBody);
            var assets=await store.ReadAssetsAsync(p.Account,token);
            var jade=assets.Items.Single(i=>i.Location==47&&i.Template.TemplateId==101);
            Check.True(jade.InstanceId!=Guid.Empty&&grants.Add(jade.InstanceId));
            Check.True(LocalItemRules.SameAssets(untouched,await store.ReadAssetsAsync(other.Account,token)));
            var claimed=await fixture.Facts();
            await Send(p,pickup);
            Check.Equal(claimed,await fixture.Facts());
        }
        var confirm=LocalDungeonSettlementTests.Confirmation(boss,member.Identity.Character);
        foreach(var received in frames.Values)received.Clear();
        await Dispatch(1,117,confirm.CompleteBody.ToArray());
        foreach(var p in players)
        {
            ushort expectedSequence=p==member?(ushort)3:(ushort)0;
            Check.Equal(expectedSequence,frames[p.Session.Id].Single(packet=>packet.Class==0&&packet.Opcode==31).Sequence);
        }
        byte[] playBody=new byte[42];playBody[10]=27;
        var play=new LocalDungeonPlayResultCommand(27,[..playBody]);
        foreach(var received in frames.Values)received.Clear();
        await Dispatch(0,46,playBody);
        Check.True(first.Snapshot.Get<LocalDungeonSettlementState>()!.ResultSent);
        Check.True(second.Snapshot.Get<LocalDungeonSettlementState>()?.ResultSent!=true);
        var exit=new LocalDungeonSettlementExitCommand(1,3,[1,3,1]);
        Check.True(!(await coordinator.ExecuteAsync(leader.Identity,exit,token)).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(leader.Identity,new LocalDungeonReturnCommand(),token)).Accepted);
        Check.True(!(await coordinator.ExecuteAsync(leader.Identity,new LocalDungeonSelectionReturnCommand(),token)).Accepted);
        Check.True(players.All(p=>Run(p).RunId==run.RunId));
        await Dispatch(1,46,playBody);
        foreach(var p in players)
        {
            foreach(ushort opcode in new ushort[]{34,35,36,37})
                Check.Equal(1,frames[p.Session.Id].Count(packet=>packet.Class==0&&packet.Opcode==opcode));
            var settled=p.Session.Snapshot.Get<LocalDungeonSettlementState>()!;
            Check.True(settled.Current(p.Account,Run(p))&&settled.ResultSent);
            Check.Equal(boss,LocalWeiyangCompletion.RequireClear(p.Account,await store.ReadAssetsAsync(p.Account,token),Run(p)));
            await CheckDefeatedMember(p,store,Run(p),boss,member.Identity.Character,token);
        }
        var cleared=await fixture.Facts();
        foreach(var p in players)await Send(p,play);
        Check.Equal(cleared,await fixture.Facts());
        await Send(leader,exit);
        Check.Equal(2,resultGuards.Count);
        Check.True(resultGuards.All(current=>current()),"A queued personal result was discarded after the party returned");
        foreach(var p in players)
        {
            Check.Equal(LocalDungeonPhase.Idle,Run(p).Phase);
            var cold=fixture.Cold();
            var restored=await cold.ReadLocalEntryAsync(p.Session.Id,p.Account.Epoch,token);
            Check.Equal(1,(await cold.ReadAssetsAsync(restored,token)).Items.Count(i=>i.Location==47));
        }
    }

    private static async Task SeedPartyCompass(LocalPartyDungeonStoreTests.Fixture fixture,string account,Guid ticket,
        LocalItemTemplate template,LocalWeiyangCompassState state,bool stalePosition=false)
    {
        var token=fixture.Token;
        await using var db=await fixture.Database.Factory.OpenAsync(token);
        using var insert=db.CreateCommand();
        insert.CommandText="""
            INSERT INTO local_asset_uid_registry(uid) VALUES(@uid);
            INSERT INTO local_asset_position_registry(account,location,slot) VALUES(@account,48,@position);
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(@account,NULL,@instance,@template,1,48,0,@attributes,@core,X'')
            """;
        insert.Parameters.AddWithValue("@account",account);
        insert.Parameters.AddWithValue("@position",stalePosition?99:0);
        insert.Parameters.AddWithValue("@uid",ticket.ToByteArray());
        insert.Parameters.AddWithValue("@instance",ticket.ToString("N"));
        insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(template));
        insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(0,0)
            {WeiyangCompass=state}));
        insert.Parameters.AddWithValue("@core",new byte[119]);
        await insert.ExecuteNonQueryAsync(token);
    }

    private sealed class PartySessionExecutor : ICommandExecutor
    {
        private readonly LocalPartyDungeonCoordinatorTests.Publisher _fixtureStates=new();
        public ILocalEntryStore Store {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalPartyAuthorityCommand authority?LocalPartyAuthority.ExecuteAsync(Store,authority,context,token)
                :_fixtureStates.ExecuteAsync(command,context,token);
    }

    private sealed class RejectSoloRoute:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException($"Shared C{packet.Opcode} fell through to a solo route");
    }
}
