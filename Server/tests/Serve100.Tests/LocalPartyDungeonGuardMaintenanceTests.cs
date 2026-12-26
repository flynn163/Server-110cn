using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPartyDungeonGuardMaintenanceTests
{
    private static readonly DateTimeOffset Now=new(2026,11,14,12,0,0,TimeSpan.Zero);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared dungeon rejects personal skill, quest and pet reports with native replies when the member scene is unbound",PersonalReports);
        yield return("Shared dungeon member saves shortcuts, combo, commands and client preferences on its own character",SharedSkillSettings);
        yield return("Training room5000 party saves personal damage and stopwatch only in practice",TrainingRoomReports);
        yield return("Shared dungeon selection and loading project the current owner's reward counts without spending them",SpecialRewardCounts);
        yield return("Shared dungeon guard preserves real personal pet clock checkpoints without changing the run",PetClock);
        yield return("Shared dungeon guard preserves real personal luck accrual without changing the run",LuckClock);
        yield return("Shared dungeon guard preserves real Battle Pass period refresh without login progress",BattlePassRefresh);
        yield return("Shared dungeon guard rejects Battle Pass login refresh with its typed outcome",LoginRejected);
        yield return("Shared dungeon guard rejects Battle Pass claims and shop visits with their typed outcome",BattlePassClaimsRejected);
        yield return("Shared dungeon Battle Pass native mission request returns its actual guard refusal",BattlePassMissionRouteRejected);
        yield return("Shared dungeon guard defers raid reward probes without reaching storage or publishing state",RewardDeferred);
        yield return("Shared dungeon guard defers raid bidding claim probes and skips in-dungeon bidding probe without throwing",BiddingClaimDeferred);
        yield return("Shared dungeon C897 service reports reply on the same session without spending personal uses",ServiceReports);
        yield return("Shared dungeon crystal contract selection returns a rejection without closing the session",
            ()=>CheckServiceRefusal(527,[1,2],"LocalCrystalSelectionRejected"));
        yield return("Shared dungeon buff equipment registration returns a rejection without closing the session",
            ()=>CheckServiceRefusal(1421,[1,0,0,0,0,0],"LocalBuffRegistrationRejected"));
        yield return("Shared dungeon automatic repair returns a rejection without spending the daily use",
            ()=>CheckServiceRefusal(23,Convert.FromHexString("00FFFFFFFF0100"),"LocalAutomaticRepairRejected"));
    }
    private static async Task SpecialRewardCounts()
    {
        await using var f=await Fixture.Create();
        var member=f.Run;
        var replies=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        foreach(var phase in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {
            var run=member with {Phase=phase};
            await f.Session.SubmitAsync(new Seed([run]));
            replies.Clear();
            await LocalDungeonSpecialRewardsModule.ProjectAsync(context,37,default);
            var reply=replies.Single();Check.Equal((byte)0,reply.Class);Check.Equal((ushort)1734,reply.Opcode);
            Check.Equal((ushort)37,reply.Sequence);Check.Bytes([1,2,225,245,5,6],reply.Body);
            Check.True(ReferenceEquals(run,f.Run));
        }
        Check.Equal(3,f.Store.Reads);Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
        var guard=new LocalPartyDungeonGuardExecutor(new LocalDungeonSpecialRewardCountExecutor(f.Store,new CountCatalog(),new FoundationExecutor()));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await guard.ExecuteAsync(
            new LocalDungeonSpecialRewardCountCommand(),new(Guid.NewGuid(),f.Session.Snapshot),default));
        Check.Equal(3,f.Store.Reads);
    }
    private static async Task TrainingRoomReports()
    {
        await using var f=await Fixture.Create();
        var damage=new LocalTrainingRoomDamageSaveCommand(99001,2,[new(101,5,150000)],false);
        var stopwatch=new LocalTrainingRoomStopwatchSaveCommand(99001,12345,false);
        await f.Session.SubmitAsync(new Seed([new LocalChannelState(LocalChannelKind.Town,true)]));
        Check.True((await f.Session.SubmitAsync(damage)).Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Rejected});
        Check.Equal(0,f.Store.Commits);

        var run=f.Run with {Gate=102,Definition=f.Run.Definition! with {Id=5000,IsTrainingRoom=true,UsesOrdinaryRewards=false}};
        await f.Session.SubmitAsync(new Seed([run]));
        await f.Session.SubmitAsync(damage);
        await f.Session.SubmitAsync(stopwatch);
        var record=f.Store.Account.Selected!.Gameplay.TrainingRoom!.Monsters.Single();
        Check.Equal(150000UL,record.Modes[2].TotalDamage);
        Check.Equal(12345U,record.StopwatchMs);
        f.UnchangedRun(run);
    }

    private static async Task SharedSkillSettings()
    {
        await using var f=await Fixture.Create();
        var run=f.Run;
        var initial=f.Account.Selected!;
        var character=initial with {Job=9,Gameplay=initial.Gameplay with {Skills=[new(46,1,8),new(77,1,102)]}};
        f.Store.Account=f.Account with {Selected=character,Characters=[character]};
        await f.Session.SubmitAsync(new Seed([f.Store.Account,new LocalChannelState(LocalChannelKind.Town,true)]));
        using var entry=new LocalEntryModule(new LocalPartyDungeonCoordinatorTests.MemoryStore(),[],()=>0);
        var routes=LocalSkillsModule.Routes(entry.Routes()).Where(r=>r.Key.Transport==TransportKind.Game)
            .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var replies=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=0;
        async Task Send(ushort opcode,byte[] body,string expected,byte[]? ack=null,bool skillsNotice=false)
        {
            replies.Clear();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,++sequence,false,body,[]);
            Check.Equal(expected,(await routes[opcode].HandleAsync(packet,context,default)).Outcome);
            var projected=replies.Select(p=>(p.Class,p.Opcode)).ToArray();
            (byte,ushort)[] expectedFrames=skillsNotice?[(0,19),(1,opcode)]:ack is not null?[(1,opcode)]:[];
            Check.True(expectedFrames.SequenceEqual(projected));Check.True(replies.All(p=>p.Sequence==sequence));
            if(ack is not null)Check.Bytes(ack,replies[^1].Body);
            if(skillsNotice)Check.Bytes(LocalSkillsModule.SkillsBody(f.Account.Selected!),replies[0].Body);
        }
        byte[] combo=[0,1,118,0,2,46,0,77,0];
        await Send(500,combo,"LocalComboChainsComboChainsSaved");
        await Send(500,combo,"LocalComboChainsUnchanged");
        byte[] commands=LocalSkillsPackets.Commands([new(46,[1,2])]);
        await Send(331,commands,"LocalSkillCommandsSkillCommandsSaved",[1,..commands]);
        byte[] locks=new byte[512];locks[5]=1;
        await Send(439,LocalSkillsPackets.CommandLocks(locks),"LocalSkillCommandLocksSkillCommandLocked");
        await Send(1417,[1,0],"LocalCinematicSkipClientPreferenceSaved");
        await Send(498,[1,0x56,0x0C,0,0],"LocalQuestNotificationsClientPreferenceSaved");
        byte[] move=[0,8,9,255,255,255,255,0,212,24,138,224];
        await Send(28,move,"LocalSkillsSlotted",[1,0,8,9]);
        Check.Equal((ushort)9,f.Account.Selected!.Gameplay.Skills.Single(s=>s.Id==46).Slot);
        await Send(778,Convert.FromHexString("A0A1A2A3A4A5A6A7A8A9AAABAC443322118877665501000000000000"),
            "LocalSkillQuickSlotSortSlotted",[1,0,0,0,0],true);
        var saved=f.Store.Account.Selected!.Gameplay;
        Check.True(LocalItemRules.SameProfile(saved,f.Account.Selected!.Gameplay));
        Check.True(saved.ComboChains!.Value.Single().ChildSkillIds.SequenceEqual(new ushort[]{46}));
        Check.Bytes([1,2],saved.SkillCommands![46].ToArray());Check.Bytes(locks,saved.CommandLocks!.Value.ToArray());
        Check.True(saved.SkippedCinematics!.Value.SequenceEqual(new ushort[]{1}));
        Check.True(saved.QuestNotifications!.Value.SequenceEqual(new ushort[]{3158}));
        Check.Equal((ushort)7,saved.Skills.Single(s=>s.Id==46).Slot);Check.Equal(character.Gameplay.Progression,saved.Progression);
        Check.Equal(7,f.Store.Commits);f.UnchangedRun(run);
        SessionCommand[] townActions=[new LocalSkillTrainCommand(new(0,0,[new(46,1,false)])),
            new LocalSkillResetCommand(0,0),new LocalSkillStyleSwitchCommand(0)];
        foreach(var command in townActions)
        {
            var result=await f.Session.SubmitAsync(command);
            Check.True(result.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Rejected,Apply:false});
        }
        foreach(var unavailable in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {Death=new(0,0,0,1,"test")},
            run with {InCinematicLayer=true},run with {Epoch=run.Epoch+1}})
        {
            await f.Session.SubmitAsync(new Seed([unavailable]));
            await Send(28,[0,7,8,255,255,255,255,0,212,24,138,224],"LocalSkillsRejected",[0,7,0]);
        }
        Check.Equal(7,f.Store.Commits);
    }
    private static async Task PersonalReports()
    {
        await using var f=await Fixture.Create();
        var before=f.Session.Snapshot;
        var quests=new LocalQuestsModule(new BlackExileHostTests.Quests(),(_,_,_,_,_)=>throw new InvalidOperationException("Refusal projected assets"));
        using var entry=new LocalEntryModule(new LocalPartyDungeonCoordinatorTests.MemoryStore(),[],()=>0);
        var routes=LocalPetRenameModule.Routes(LocalPetHatchModule.Routes(quests.Routes(LocalSkillsModule.Routes(entry.Routes()))))
            .Where(row=>row.Key.Transport==TransportKind.Game).Concat(LocalEquipmentCraftModule.Routes()).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        (ushort Opcode,byte[] Body,string Outcome,byte[]? Reply)[] reports=[
            (500,[0,1,118,0,0],"LocalComboChainsRejected",null),
            (331,[0],"LocalSkillCommandsRejected",[0]),
            (33,[33,0,1,0,1,0],"LocalQuestsRejected",[0,7,0]),
            (1417,[1,0],"LocalCinematicSkipRejected",null),
            (498,[0],"LocalQuestNotificationsRejected",null),
            (102,[7,100,0],"LocalPetHatchRejected",[0,0,0]),
            (100,new PacketWriter().U16(1).U8(7).Block([65]).Bytes(),"LocalPetRenameRejected",[0,0,0]),
            (272,new PacketWriter().U8(0).U16(1).U8(7).U16(1).I32(-1).Bytes(),"LocalPetEnchantRejected",[0,19,0]),
            (272,new PacketWriter().U8(0).U16(1).U8(0).U16(1).I32(-1).Bytes(),"LocalEquipmentCraftRejected",[0,19,0])];
        ushort sequence=0;
        foreach(var report in reports)
        {
            frames.Clear();
            var request=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,report.Opcode,++sequence,false,report.Body,[]);
            Check.Equal(report.Outcome,(await routes[report.Opcode].HandleAsync(request,context,default)).Outcome);
            if(report.Reply is null)Check.Equal(0,frames.Count);
            else
            {
                var reply=frames.Single();
                Check.Equal((byte)1,reply.Class);Check.Equal(report.Opcode,reply.Opcode);Check.Equal(sequence,reply.Sequence);
                Check.Bytes(report.Reply,reply.Body);
            }
        }
        Check.True(before.Modules!.SequenceEqual(f.Session.Snapshot.Modules!));
        Check.Equal(0,f.Probe.Calls);Check.Equal(0,f.Store.Reads);Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
    }
    private static async Task PetClock()
    {
        await using var f=await Fixture.Create();var run=f.Run;
        var result=await f.Session.SubmitAsync(new LocalPetClockCommand());
        Check.True(result.Outcome is LocalPetCareOutcome {Apply:true,Failed:false});
        Check.Equal((byte)78,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Pet!.Satiety);
        Check.Equal(1,f.Store.Commits);Check.Equal(1,f.Probe.Calls);f.UnchangedRun(run);
        Check.True(result.Outcome!.StateChanges.All(s=>s is LocalAccountSnapshot or LocalAssetsSnapshot));
        var repeat=await f.Session.SubmitAsync(new LocalPetClockCommand());
        Check.True(repeat.Outcome is LocalPetCareOutcome {Apply:false,Failed:false});
        Check.Equal(1,f.Store.Commits);f.UnchangedRun(run);
    }
    private static async Task LuckClock()
    {
        await using var f=await Fixture.Create();var run=f.Run;
        var request=new LocalDungeonLuckTickCommand(f.Account.Selected!.Id,1);
        var result=await f.Session.SubmitAsync(request);
        Check.True(result.Outcome is LocalDungeonLuckTickOutcome {Status:"Accrued"});
        Check.Equal(5010,f.Account.Selected!.Gameplay.Progression.LuckPoints);
        Check.Equal(0,f.Account.Selected.Gameplay.Progression.LuckPlayMinutes);
        Check.Equal(60001L,f.Session.Snapshot.Get<LocalDungeonLuckClock>()!.Timestamp);
        Check.Equal(1,f.Store.Commits);Check.Equal(1,f.Probe.Calls);f.UnchangedRun(run);
        Check.True(result.Outcome!.StateChanges.All(s=>s is LocalAccountSnapshot or LocalAssetsSnapshot or LocalDungeonLuckClock));
        var repeat=await f.Session.SubmitAsync(request);
        Check.True(repeat.Outcome is LocalDungeonLuckTickOutcome {Status:"Skipped"});
        Check.Equal(1,f.Store.Commits);f.UnchangedRun(run);
    }
    private static async Task BattlePassRefresh()
    {
        await using var f=await Fixture.Create();var run=f.Run;var prior=f.Account.Premium.BattlePass;
        var result=await f.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand(CountLogin:false));
        Check.True(result.Outcome is LocalBattlePassOutcome {Status:"MissionsRefreshed"});
        var current=f.Account.Premium.BattlePass;
        Check.Equal(LocalBattlePassMissionRules.DailyPeriod(Now),current.MissionState.DailyPeriod);
        Check.Equal(LocalBattlePassMissionRules.WeeklyPeriod(Now),current.MissionState.WeeklyPeriod);
        Check.Equal(prior.MissionState.LastLoginDay,current.MissionState.LastLoginDay);
        Check.Equal(prior.Experience,current.Experience);Check.Equal(prior.Claims,current.Claims);
        Check.True(current.MissionState.Daily.All(m=>m.Progress==0&&!m.Claimed));
        Check.Equal(1,f.Store.Commits);Check.Equal(1,f.Probe.Calls);f.UnchangedRun(run);
        Check.True(result.Outcome!.StateChanges.All(s=>s is LocalAccountSnapshot or LocalAssetsSnapshot));
        var repeat=await f.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand());
        Check.True(repeat.Outcome is LocalBattlePassOutcome {Status:"MissionsCurrent"});
        Check.Equal(1,f.Store.Commits);f.UnchangedRun(run);
    }
    private static async Task LoginRejected()
    {
        await using var f=await Fixture.Create();var before=f.Session.Snapshot;
        var result=await f.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand(CountLogin:true));
        Check.True(result.Outcome is LocalBattlePassOutcome {Status:"Rejected"});
        f.UnchangedRefusal(before,result);
    }
    private static async Task BattlePassClaimsRejected()
    {
        await using var f=await Fixture.Create();var before=f.Session.Snapshot;
        SessionCommand[] requests=[new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Daily,33),
            new LocalBattlePassShopVisitCommand(),new LocalBattlePassClaimCommand(new(0,0,1)),new LocalBattlePassSocialReadCommand(false)];
        foreach(var request in requests)
        {
            var result=await f.Session.SubmitAsync(request);
            Check.True(result.Outcome is LocalBattlePassOutcome {Status:"Rejected",Reason:not null},"Shared entry must preserve the Battle Pass result contract");
            f.UnchangedRefusal(before,result);
        }
    }
    private static async Task BattlePassMissionRouteRejected()
    {
        await using var f=await Fixture.Create();
        await f.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand());
        int writes=f.Store.Commits;var before=f.Account;var run=f.Run;
        var season=BattlePassMissionTests.Definition() with {Schedule=LocalBattlePassSchedule.Permanent};
        var handler=LocalBattlePassModule.Routes([],()=>season).Single(route=>route.Key.Opcode==1767).Value;
        var replies=new List<WirePacket>();
        var context=new RouteContext(f.Session,(bytes,_)=>
        {replies.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        // Native C1767 shape from the live shared-entry rejection. Reserved
        // bytes are independent of the production builder; shop visit action0.
        byte[] body=Convert.FromHexString("0100000000000000210000000000020001000000000000000000000000");
        for(ushort sequence=72;sequence<=73;sequence++)
        {
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1767,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,context,default);
            Check.Equal("LocalBattlePassRejected",result.Outcome);
            Check.Equal("This action is unavailable for the current shared dungeon scene",result.Detail);
            Check.Bytes([0,0,0],replies.Single(reply=>reply.Class==1&&reply.Opcode==1767&&reply.Sequence==sequence).Body);
        }
        Check.Equal(writes,f.Store.Commits);Check.Equal(before,f.Account);f.UnchangedRun(run);Check.True(f.Session.Snapshot.Active);
    }
    private static async Task ServiceReports()
    {
        await using var f=await Fixture.Create();
        var run=f.Run;var account=f.Account;
        var handler=LocalCharacterServiceModule.Routes(LocalHpMpModule.Routes(LocalSevenBuffModule.Routes())).Single().Value;
        var replies=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            replies.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        foreach(byte slot in new byte[]{3,4,3})
        {
            byte[] body=new byte[76];body[0]=1;body[2]=slot;
            ushort sequence=checked((ushort)(replies.Count+1));
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,897,sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(request,context,default);
            Check.Equal(slot==3?"LocalSevenBuffRejected":"LocalHpMpRecoveryRejected",result.Outcome);
            Check.Equal((int)sequence,replies.Count);
            var reply=replies[^1];Check.Equal((byte)1,reply.Class);Check.Equal((ushort)897,reply.Opcode);
            Check.Equal(sequence,reply.Sequence);
            Check.Bytes(slot==3?LocalCharacterServiceModule.Packet(account.Premium.Services,account.Selected!.Gameplay.CharacterServices,Now):new byte[4],reply.Body);
        }
        Check.Equal(account,f.Account);Check.Equal(0,f.Store.Commits);Check.Equal(0,f.Probe.Calls);f.UnchangedRun(run);
    }
    private static async Task CheckServiceRefusal(ushort opcode,byte[] body,string expected)
    {
        await using var f=await Fixture.Create();
        var before=f.Session.Snapshot;
        var routes=LocalBuffRegistrationModule.Routes(LocalCrystalContractModule.Routes(
            LocalAutomaticRepairModule.Routes(LocalCommerceModule.Routes())));
        var handler=routes.Single(route=>route.Key.Opcode==opcode).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        for(ushort sequence=1;sequence<=2;sequence++)
        {
            frames.Clear();
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            Check.Equal(expected,(await handler.HandleAsync(request,context,default)).Outcome);
            var reply=frames.Single(frame=>frame.Class==1&&frame.Opcode==opcode);
            Check.Equal(sequence,reply.Sequence);Check.Bytes([0,0,0],reply.Body);
        }
        Check.True(before.Modules!.SequenceEqual(f.Session.Snapshot.Modules!));
        Check.Equal(0,f.Probe.Calls);Check.Equal(0,f.Store.Commits);
    }
    private static async Task RewardDeferred()
    {
        await using var f=await Fixture.Create();var before=f.Session.Snapshot;
        var result=await f.Session.SubmitAsync(new LocalRaidRewardClaimNextCommand());
        Check.True(result.Outcome is LocalRaidRewardClaimOutcome {Result:LocalRaidRewardClaimStatus.Deferred});
        f.UnchangedRefusal(before,result);
    }
    private static async Task BiddingClaimDeferred()
    {
        await using var f=await Fixture.Create();var before=f.Session.Snapshot;
        var claim=await f.Session.SubmitAsync(new LocalRaidBiddingClaimNextCommand());
        Check.True(claim.Outcome is LocalRaidBiddingPlayerOutcome {Result:LocalRaidBiddingPlayerStatus.None});
        f.UnchangedRefusal(before,claim);

        var bid=await f.Session.SubmitAsync(new LocalRaidBiddingBidCommand(0,100_000,1));
        Check.True(bid.Outcome is LocalRaidBiddingPlayerOutcome {Result:LocalRaidBiddingPlayerStatus.Rejected});
        f.UnchangedRefusal(before,bid);

        // LocalRaidBiddingModule wraps all game C2S routes and must never throw or emit N488 inside a shared dungeon.
        var module=new LocalRaidBiddingModule(null!,null!,null!);
        var wrapped=module.Routes([new KeyValuePair<RouteKey,IFrameHandler>(
            new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,1270),
            new StubOkHandler())]).Single(r=>r.Key.Opcode==1270).Value;
        await f.Session.SubmitAsync(new Seed([new LocalChannelState(LocalChannelKind.Town,true)]));
        var sent=new List<WirePacket>();
        var context=new RouteContext(f.Session,(raw,_)=>{
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var ping=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1270,1,false,[],[]);
        Check.Equal("StubOk",(await wrapped.HandleAsync(ping,context,default)).Outcome);
        Check.Equal(0,sent.Count);
        Check.Equal(0,f.Probe.Calls);
        Check.Equal(0,f.Store.Commits);
    }
    private sealed class StubOkHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("StubOk"));
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public readonly Store Store=new();
        public readonly Probe Probe;
        public readonly GameSession Session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()!;
        private Fixture()
        {
            ICommandExecutor executor=new LocalBattlePassExecutor(Store,BattlePassMissionTests.Definition(),new Items(),new FoundationExecutor(),()=>Now);
            executor=new LocalDungeonLuckExecutor(Store,new LuckPolicy(),executor,new Clock());
            executor=new LocalPetCareExecutor(Store,new PetCatalog(),executor,()=>Now.ToUnixTimeMilliseconds());
            executor=new LocalDungeonSpecialRewardCountExecutor(Store,new CountCatalog(),executor);
            executor=new LocalSkillsExecutor(Store,new LocalComboChainTests.ActiveCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),executor);
            Probe=new(executor);Session=new(8,new Publisher(new LocalPartyDungeonGuardExecutor(Probe)));
        }
        public static async Task<Fixture> Create()
        {
            var f=new Fixture();var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,id:100330838);
            pet=pet with {Location=3,Slot=26,Pet=pet.Pet! with {Level=1,Exp=0,ModeFlag=0,Evolution=0,EvolutionProgress=0,TailFlag=0,
                SatietyClock=new(f.Session.Id,1,Now.ToUnixTimeMilliseconds()-120000,80,LocalPetClockMode.Spending,60,360,100,new('A',64))}};
            var profile=LocalGameplayProfile.Empty with {Initialized=true,SpecialAssets=new([pet]),
                Progression=LocalProgressionState.Empty with {Hp=100,Mp=100,LuckPoints=5000,LuckPlayMinutes=1}};
            var character=new LocalCharacter(1,0,"Maintenance",0,100,0,1,
                new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100)),1,0,10,10,0,0,""){Gameplay=profile};
            var definition=BattlePassMissionTests.Definition();
            var pass=LocalBattlePassMissionRules.Refresh(LocalBattlePassState.Empty,definition,Now.AddDays(-1),new Random(7));
            var premium=LocalAccountPremium.Empty with {BattlePass=pass};
            var account=new LocalAccountSnapshot("cloud:9001",f.Session.Id,1,LocalEntryPhase.TownReady,[character],character){Premium=premium};
            Check.True(LocalEntryRules.Owns(account,f.Session.Id),"Maintenance fixture must retain a supported account identity and current owner");
            var assets=new LocalAssetsSnapshot(f.Session.Id,1,1,1,[]){Premium=premium};
            var dungeon=new LocalPartyDungeonCoordinatorTests.DungeonCatalog().Definition;
            var run=new LocalDungeonState(f.Session.Id,1,1,LocalDungeonPhase.Ready,1,[dungeon.Id],dungeon,123)
                {RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),PartyMemberCount=2,Room=dungeon.Start,
                    InitializedRooms=ImmutableHashSet.Create((dungeon.Start.X,dungeon.Start.Y))};
            f.Store.Account=account;f.Store.Assets=assets;
            await f.Session.SubmitAsync(new Seed([account,assets,run,new LocalDungeonLuckClock(f.Session.Id,1,1,1)]));
            Check.True(run.Current(account));return f;
        }
        public void UnchangedRun(LocalDungeonState expected)
        {Check.True(ReferenceEquals(expected,Run));Check.True(Run.Current(Account));}
        public void UnchangedRefusal(SessionSnapshot before,SessionResult result)
        {
            Check.True(result.Outcome!.StateChanges.IsEmpty);
            Check.True(before.Modules!.SequenceEqual(Session.Snapshot.Modules!));
            Check.Equal(0,Probe.Calls);Check.Equal(0,Store.Reads);Check.Equal(0,Store.Prepares);Check.Equal(0,Store.Commits);
        }
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private sealed record Seed(ImmutableArray<IModuleState> States):SessionCommand;
    private sealed record Seeded(ImmutableArray<IModuleState> StateChanges):IModuleOutcome {public string Status=>"Seeded";}
    private sealed class Publisher(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",new Seeded(seed.States))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Probe(ICommandExecutor inner):ICommandExecutor
    {
        public int Calls;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;return inner.ExecuteAsync(command,context,token);}
    }
    private sealed class Clock:TimeProvider
    {public override long TimestampFrequency=>1000;public override long GetTimestamp()=>60001;}
    private sealed class LuckPolicy:ILocalDungeonLuckPolicy
    {
        public string Hash=>new('A',64);public int PointsPerFatigue=>10;public int PointsPerPlayInterval=>10;public int PlayIntervalMinutes=>2;
        public int LookupMultiplier(int points)=>1;public int LookupRareDeduction(int level,int difference)=>0;
    }
    private sealed class CountCatalog:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)
            =>throw new InvalidOperationException("Displaying reward counts must not plan a reward");
    }
    private sealed class PetCatalog:ILocalPetCareCatalog
    {
        public LocalPetCareDefinition? GetPet(uint id)=>id==100330838?new(id,new('A',64),258,new('A',64),1,20,1,20,60,360,100,10,new('A',64)):null;
        public LocalPetFeedDefinition? GetFeed(uint id)=>null;
    }
    private sealed class Items:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private sealed class Store:ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;
        public int Reads,Prepares,Commits;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Reads++;Check.True(LocalAssetsRules.SameAccountFacts(expected,Account));return Task.FromResult(Assets);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new InvalidOperationException("Maintenance must retain the personal gameplay transaction");
        public ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        {LocalPetCareRules.ValidatePlan(expected,before,plan);return PrepareGameplayChangeAsync(expected,before,plan.Character,plan.Assets,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareBattlePassMissionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalBattlePassMissionPlan plan,CancellationToken token)
        {LocalBattlePassMissionRules.ValidatePlan(expected,before,plan);return PrepareGameplayChangeAsync(expected,before,expected.Selected!,plan.Assets,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Check.True(LocalAssetsRules.SameAccountFacts(expected,Account));Prepares++;
            var actual=next with {Revision=before.Revision+1,AccountRevision=before.AccountRevision+(next.Premium!=before.Premium?1:0)};
            var account=LocalAssetsRules.ProposedGameplayAccount(expected,before,character,actual);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,account,actual));
        }
        private sealed class Write(Store store,LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit(){store.Commits++;store.Account=account;store.Assets=assets;}
            public void Dispose(){}
        }
    }
}
