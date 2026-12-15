using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidPhase2HostProjectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Phase2 SingleRaw metadata flags project Normal=0 and Guide=1 across shared and local views",SingleRawMetadataAndLocalViewProjection);
        yield return("Phase2 N574 unified 1/2/3 raid state machine and N583/N584 countdown clocks cover 3/6/7",StateAndTimerCountdownProjection);
        yield return("Phase2 N571 participation covers enter, clear, Siroco terminal, retreat, kick and occupancy snapshot",DungeonParticipationProjection);
        yield return("Phase2 Ozma N2066 sanity and N578 member tail project initial, current, scene and delta updates",OzmaSanityAndMemberTailProjection);
        yield return("Phase2 N576 offline, N823 disconnect slot, C660 rejoin, C652 card, C658 skip break and Siroco guide C39 routes",Phase2RoutesAndDisconnectNotices);
        yield return("Phase2 N588+N587 settlement rewards and failure banners deliver before raid removal without duplicate popups",SettlementRewardAndFailureDelivery);
        yield return("Phase2 Ozma guide settlement splits N587 party_card(0) and squad_item(3) and waits for town restoration",OzmaGuideSettlementSplitsChannelsAndWaitsForTownRestoration);
        yield return("Normal Ozma coalesced town rewards survive phase two reset after the full rest",()=>CoalescedSettlementAfterBreak(7));
        yield return("Normal Siroco coalesced phase reward precedes phase two after the full rest",()=>CoalescedSettlementAfterBreak(6));
    }

    private sealed class IdleExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("Idle"));
    }

    private sealed record SeedStateCommand(params IModuleState[] States):SessionCommand;
    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> StateChanges):IModuleOutcome
    {
        public string Status=>"Seed";
    }
    private sealed class SeedExecutor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SeedStateCommand seed
                ?ValueTask.FromResult(new CommandEffect("Seed",new SeedStateOutcome(seed.States.ToImmutableArray())))
                :ValueTask.FromResult(new CommandEffect("Idle"));
    }

    private static LocalCharacterStats Stats()
    {
        string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
        return new(keys.ToImmutableDictionary(key=>key,key=>key is "hp_max" or "mp_max"?100L:0L));
    }

    private static LocalCharacter MakeCharacter(ushort uid,string name,ushort town=98,byte area=2,ushort clearedQuest=1001)
        =>new(uid,0,name,2,100,0,0,Stats(),town,area,820,200,5,0,new('A',64))
        {
            Gameplay=new([],new(0,0,0,1,156,156,0,100,100),
                LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(clearedQuest,1)},true)
        };

    private static LocalRaidLobbyDefinition MakeLobby(byte raidType)
    {
        byte channelType=raidType==3?(byte)50:raidType==6?(byte)67:(byte)76;
        ushort town=raidType==3?(ushort)59:raidType==6?(ushort)83:(ushort)98;
        return new(raidType,channelType,95,1001,new(town,1,820,200,5),new(town,2,900,260,5),767,768,1,12,true,true,new('A',64))
        {
            MaximumParties=3,
            PreyDeck=raidType==3?new(59,3,900,260,5):null,
            NormalEntryCosts=[new(501,1)],
            SingleEntryCosts=[new(501,1)]
        };
    }

    private static StageProgram MakeProgram(byte raidType,LocalRaidMode mode=LocalRaidMode.Normal)
    {
        var span=new StageSourceSpan($"etc/raid/type{raidType}.etc",1,100,new('B',64));
        var sym=new StageSymbol(50,"MAIN HP");
        var dgn0=new StageDungeonId(raidType==6?(mode==LocalRaidMode.Guide?100000387:100000260):raidType==7?100000601:4988);
        var dgn1=new StageDungeonId(raidType==6?100000411:raidType==7?100000610:5003);
        var stage0=new StageDefinition(0,"Phase1",new("p1.img",0),1,
            [new(dgn0,null,new(sym,1000),StageDungeonState.Open,3,null,null,null,null,span)],[],[],[],[],[],[],span);
        var stage1=new StageDefinition(1,"Phase2",new("p2.img",0),1,
            [new(dgn1,null,new(sym,1000),StageDungeonState.Open,3,null,null,null,null,span)],[],[],[],[],[],[],span);
        var src=new StageResourceIdentity(span.ResourcePath,new('1',64),new('2',64),span.ResourcePath+".sym",new('3',64),new('4',64))
            {Archive=new(new('5',64),128)};
        return new(raidType,src,ImmutableDictionary<string,StageSymbol>.Empty.Add(sym.Name,sym),
            new(2,[1800,2400],3600,300,30,[0,0],null,12,3,1,[98,2],300,[]),
            new(null,[],[],[],[],[]),[stage0,stage1],[]){Mode=mode};
    }

    private static LocalRaidSharedRuntime BuildRuntime(
        byte raidType,
        LocalSharedRaid raid,
        ImmutableArray<LocalSharedRaidParty> parties,
        StageExecutionState stage,
        LocalRaidMechanicsSnapshot mechanics,
        LocalRaidRuntimeOrigin origin,
        StageExecutionState? initialStage=null,
        LocalRaidMechanicsSnapshot? initialMechanics=null,
        ImmutableDictionary<Guid,LocalRaidSharedRun>? runs=null,
        ImmutableArray<LocalRaidSharedRuntimeEvent>? history=null,
        LocalRaidSharedRuntimePhase phase=LocalRaidSharedRuntimePhase.Running)
    {
        var program=MakeProgram(raidType,raid.Mode==LocalRaidMode.Guide?LocalRaidMode.Guide:LocalRaidMode.Normal);
        var lobby=MakeLobby(raidType);
        var initStage=initialStage??stage;
        var initMech=initialMechanics??mechanics;
        var members=raid.Members.Select(m=>m.Identity.Uid).ToImmutableArray();
        var image=new LocalRaidInitializationImage("test","id",program.Source,initStage.Scope,Guid.NewGuid(),
            origin.StartedAtTick,origin.StartedAtUtc,origin.TimestampFrequency,origin.OwnerSeed,members,[],
            [new(new(50,"MAIN HP"),1000,"hp")],
            [new(program.Stages[0].Dungeons[0].Id,StageDungeonState.Open,StageDungeonState.Open,"init")],
            initMech);
        var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,parties,lobby,program,image,initStage,initMech);
        var events=history??[new LocalRaidSharedRuntimeEvent(1,LocalRaidSharedRuntimeEventKind.Activation,null,raid.Leader,null,[])
            {PhaseGeneration=initStage.Scope.PhaseGeneration}];
        return new(raid.RaidId,1,1,phase,reservation,stage,mechanics,origin,null,
            runs??ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,
            ImmutableHashSet<LocalPlayerIdentity>.Empty,events,events.Length+1);
    }

    private static (sbyte Kind,uint Index,uint ValueA,uint ValueB) ReadTimer(byte[] body)
    {
        Check.Equal(13,body.Length);
        return((sbyte)body[0],
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1,4)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5,4)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9,4)));
    }

    private static (byte Key,uint Seconds) ReadRemaining(byte[] body)
    {
        Check.Equal(5,body.Length);
        return(body[0],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1,4)));
    }

    internal static (uint Dungeon,byte Kind,ushort[] Members)[] ReadParticipation(byte[] body)
    {
        var reader=new PacketReader(body);
        int count=reader.U8();
        var rows=new (uint,byte,ushort[])[count];
        for(int i=0;i<count;i++)
        {
            uint dgn=reader.U32();
            byte kind=reader.U8();
            int mCount=reader.U8();
            var members=new ushort[mCount];
            for(int j=0;j<mCount;j++)members[j]=reader.U16();
            rows[i]=(dgn,kind,members);
        }
        reader.End();
        return rows;
    }

    private static (uint Uid,uint Current,uint Max,byte InChaos)[] ReadSanity(byte[] body)
    {
        var reader=new PacketReader(body);
        uint count=reader.U32();
        var rows=new (uint,uint,uint,byte)[count];
        for(int i=0;i<count;i++)
            rows[i]=(reader.U32(),reader.U32(),reader.U32(),reader.U8());
        reader.End();
        return rows;
    }

    private static async Task SingleRawMetadataAndLocalViewProjection()
    {
        await using var session=new GameSession(8,new SeedExecutor());
        var identity=new LocalPlayerIdentity(session,"cloud:1",session.Id,1,101,1,76,76,1);
        var member=new LocalSharedRaidMember(identity,"GUIDEHERO",2,1,100,1,0,Guid.NewGuid(),1);
        var normalShared=new LocalSharedRaid(Guid.NewGuid(),3,76,76,7,LocalRaidPhase.Recruiting,[79,90,77,65],7,new('A',64),1,identity,[member])
            {Mode=LocalRaidMode.Normal};
        var guideShared=normalShared with {Mode=LocalRaidMode.Guide};

        Check.Equal((byte)0,LocalRaidSharedProjection.Metadata(normalShared).Flags.SingleRaw);
        Check.Equal((byte)1,LocalRaidSharedProjection.Metadata(guideShared).Flags.SingleRaw);
        Check.True(!LocalRaidSharedProjection.SameMetadata(normalShared,guideShared));

        Check.Equal((byte)0,LocalRaidSharedFrames.Metadata(normalShared with {Phase=LocalRaidPhase.Running},0,2).Flags.SingleRaw);
        Check.Equal((byte)1,LocalRaidSharedFrames.Metadata(guideShared with {Phase=LocalRaidPhase.Running},0,2).Flags.SingleRaw);

        var character=MakeCharacter(101,"GUIDEHERO",98,1);
        var account=new LocalAccountSnapshot("cloud:1",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        var channel=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,1,820,200,5)){SelectionGeneration=1};
        var context=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){ChannelId=76};

        foreach(var (mode,expectedSingle) in new[]{(LocalRaidMode.Normal,(byte)0),(LocalRaidMode.Guide,(byte)1)})
        {
            var localRaid=new LocalRaidState(session.Id,1,101,1,Guid.NewGuid(),5,7,mode,LocalRaidPhase.Recruiting,[79,90],7,101,[101],new('A',64));
            await session.SubmitAsync(new SeedStateCommand(account,channel,localRaid));
            var view=LocalRaidModule.View(localRaid,account,context);
            Check.Equal(expectedSingle,view.Flags.SingleRaw);
        }

        var unsupportedHard=new LocalRaidState(session.Id,1,101,1,Guid.NewGuid(),6,7,LocalRaidMode.Hard,LocalRaidPhase.Recruiting,[79,90],7,101,[101],new('A',64));
        await session.SubmitAsync(new SeedStateCommand(account,channel,unsupportedHard));
        Check.Throws<ProtocolException>(()=>LocalRaidModule.View(unsupportedHard,account,context));
    }

    private static async Task StateAndTimerCountdownProjection()
    {
        await using var session=new GameSession(8,new IdleExecutor());
        var origin=new LocalRaidRuntimeOrigin(1000,10_000,DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),0xABCD);

        foreach(byte raidType in new byte[]{3,6,7})
        {
            int ch=raidType==3?50:raidType==6?67:76;
            var identity=new LocalPlayerIdentity(session,"cloud:1",session.Id,1,101,1,ch,(byte)ch,1);
            var member=new LocalSharedRaidMember(identity,"LEADER",2,1,100,1,11,Guid.NewGuid(),1);
            var raid=new LocalSharedRaid(Guid.NewGuid(),1,ch,(byte)ch,raidType,LocalRaidPhase.Running,[82,65,73,68],7,new('A',64),1,identity,[member]);
            var scope0=new StageExecutionScope(Guid.NewGuid(),1,raid.RaidId,raidType,0,1,StageRuntimeKernel.SourceIdentity(MakeProgram(raidType)));

            // 1. Preparation countdown: state=1, substate=0, N583(7,99999) + N584(1,30)
            var prepStage=new StageExecutionState(scope0,1,10_000,false,ImmutableDictionary<int,int>.Empty,
                ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty,ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty,[],0);
            var prepSource=new LocalRaidSharedSourceSnapshot(scope0,1,10_000,1_810_000,3_610_000,null,null,
                ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){StartAtTick=40_000,PreparationStarted=false};
            var prepMech=new LocalRaidMechanicsSnapshot(scope0,[101]){SharedSource=prepSource};
            var prepRuntime=BuildRuntime(raidType,raid,[],prepStage,prepMech,origin);

            var initFrames=LocalRaidSharedFrames.Initial(prepRuntime);
            Check.Bytes([1,0],initFrames.Single(f=>f.Opcode==LocalRaidPackets.StateOpcode).Body);
            Check.True(initFrames.Any(f=>f.Opcode==LocalRaidPackets.PrepareOpcode&&f.Body.Length==0));
            Check.True(!LocalRaidSharedFrames.Current(prepRuntime).Any(f=>f.Opcode==LocalRaidPackets.PrepareOpcode));
            Check.Equal(((sbyte)7,99999u,1_700_000_030u,30u),ReadTimer(initFrames.Single(f=>f.Opcode==LocalRaidStagePackets.TimerOpcode).Body));
            Check.Equal(((byte)1,30u),ReadRemaining(initFrames.Single(f=>f.Opcode==LocalRaidStagePackets.RemainingOpcode).Body));

            // 2. Preparation finished -> Phase 0 active combat: state=2, substate=0, N584(0, effectiveRemain)
            // Test min(PhaseDeadlineTick, TotalDeadlineTick): TotalDeadlineTick is tighter (10_000 + 900_000 => 860s left at tick 50_000).
            var combatStage=prepStage with {ClockTick=50_000};
            var combatSource=prepSource with {PreparationStarted=true,StartAtTick=null,PhaseDeadlineTick=1_810_000,TotalDeadlineTick=910_000};
            var combatRuntime=BuildRuntime(raidType,raid,[],combatStage,prepMech with {SharedSource=combatSource},origin,prepStage,prepMech);

            var combatFlip=LocalRaidSharedFrames.CombatStarted(combatRuntime);
            Check.Equal(raidType==6?3:2,combatFlip.Length);
            Check.Equal(LocalRaidPackets.StateOpcode,combatFlip[0].Opcode);
            Check.Bytes([2,0],combatFlip[0].Body);
            if(raidType==6)
            {
                Check.Equal(LocalRaidStagePackets.TimerOpcode,combatFlip[1].Opcode);
                Check.Equal(((sbyte)7,99999u,0u,0u),ReadTimer(combatFlip[1].Body));
            }
            Check.Equal(LocalRaidStagePackets.RemainingOpcode,combatFlip[^1].Opcode);
            Check.Equal(((byte)0,860u),ReadRemaining(combatFlip[^1].Body));

            var timerKey=new StageTimerKey(StageTimerFamily.Ordinary,3,100000601);
            var activeTimer=new StagePendingTimer(timerKey,120,170_000,1);
            var combatWithTimer=combatRuntime with {Stage=combatStage with {Timers=ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty.Add(timerKey,activeTimer)}};
            var currentCombat=LocalRaidSharedFrames.Current(combatWithTimer);
            Check.Bytes([2,0],currentCombat.Single(f=>f.Opcode==LocalRaidPackets.StateOpcode).Body);
            Check.Equal(((byte)0,860u),ReadRemaining(currentCombat.Single(f=>f.Opcode==LocalRaidStagePackets.RemainingOpcode).Body));
            Check.Equal(((sbyte)3,100000601u,1_700_000_160u,120u),ReadTimer(currentCombat.Single(f=>f.Opcode==LocalRaidStagePackets.TimerOpcode).Body));

            // VM Scheduled & Reset timer requests inside Plans:
            var scheduledPlan=new StageExecutionPlan(scope0,1,Guid.NewGuid(),"dep",combatStage,
                [new StageTimerScheduledRequest(activeTimer),new StageTimerResetRequest(new(StageTimerFamily.Ordinary,-2,777))],[],1,false);
            var timerEvent=new LocalRaidSharedRuntimeEvent(5,LocalRaidSharedRuntimeEventKind.Clock,null,null,null,[scheduledPlan]){PhaseGeneration=1};
            var timerFrames=LocalRaidSharedFrames.Plans(timerEvent,null,0,combatRuntime);
            var emittedTimers=timerFrames.Where(f=>f.Opcode==LocalRaidStagePackets.TimerOpcode).Select(f=>ReadTimer(f.Body)).ToArray();
            Check.Equal(2,emittedTimers.Length);
            Check.Equal(((sbyte)3,100000601u,1_700_000_160u,120u),emittedTimers[0]);
            Check.Equal(((sbyte)-2,777u,0u,0u),emittedTimers[1]);

            // Expired deadline clamps relative seconds to 0 without underflow:
            var expiredVals=LocalRaidSharedFrames.ComputeTimerValues(origin,200_000,170_000);
            Check.Equal(0u,expiredVals.RelativeSeconds);

            // 3. Phase 1 cleared -> Phase break intermission: state=3, substate=0, N583(14,99999) [+ N583(13,99999) for Siroco] + N584(1,breakSec)
            var clearedStage=combatStage with {ClockTick=200_000,Cleared=true};
            var breakSource=combatSource with {NextPhaseAtTick=500_000};
            var breakRuntime=combatRuntime with {Stage=clearedStage,Mechanics=prepMech with {SharedSource=breakSource}};
            var breakEvent=new LocalRaidSharedRuntimeEvent(6,LocalRaidSharedRuntimeEventKind.Clear,null,identity,null,[])
            {
                SourceEffects=[new LocalRaidSharedPhaseEffect(scope0,Guid.NewGuid(),1,500_000)],
                PhaseGeneration=scope0.PhaseGeneration
            };
            foreach(var frames in new[]{LocalRaidSharedFrames.Plans(breakEvent,null,0,breakRuntime),LocalRaidSharedFrames.Current(breakRuntime)})
            {
                Check.Bytes([3,0],frames.Single(f=>f.Opcode==LocalRaidPackets.StateOpcode).Body);
                Check.Equal(((byte)1,300u),ReadRemaining(frames.Single(f=>f.Opcode==LocalRaidStagePackets.RemainingOpcode).Body));
                var breakTimers=frames.Where(f=>f.Opcode==LocalRaidStagePackets.TimerOpcode).Select(f=>ReadTimer(f.Body)).ToArray();
                Check.Equal(raidType==6?2:1,breakTimers.Length);
                Check.Equal(((sbyte)14,99999u,1_700_000_490u,300u),breakTimers[0]);
                if(raidType==6)Check.Equal(((sbyte)13,99999u,1_700_000_490u,300u),breakTimers[1]);
            }

            // 4. Phase 2 combat start: state=2, substate=1 + N584(0, phase2Remain)
            var scope1=scope0 with {StageIndex=1,PhaseGeneration=2};
            var phase2Timer=new StagePendingTimer(new(StageTimerFamily.Ordinary,13,99999),40,540_000,2);
            var stage1State=new StageExecutionState(scope1,1,500_000,false,ImmutableDictionary<int,int>.Empty.Add(50,1000),
                ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty.Add(new(5003),StageDungeonState.Open),
                ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty.Add(phase2Timer.Key,phase2Timer),[],0);
            var phase2Source=new LocalRaidSharedSourceSnapshot(scope1,1,500_000,2_900_000,null,null,null,
                ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty);
            var phase2Runtime=combatRuntime with {Stage=stage1State,Mechanics=new LocalRaidMechanicsSnapshot(scope1,[101]){SharedSource=phase2Source}};
            var phase2Plan=new StageExecutionPlan(scope1,0,Guid.NewGuid(),"dep",stage1State,[],[],1,false);
            var phase2Event=new LocalRaidSharedRuntimeEvent(7,LocalRaidSharedRuntimeEventKind.Clock,null,null,null,[])
            {
                SourceEffects=[new LocalRaidSharedVmStepEffect(scope1,Guid.NewGuid(),phase2Plan),new LocalRaidSharedPhaseEffect(scope0,Guid.NewGuid(),1,500_000)],
                PhaseGeneration=2
            };
            var phase2Frames=LocalRaidSharedFrames.Plans(phase2Event,null,0,phase2Runtime);
            Check.Bytes([2,1],phase2Frames.Single(f=>f.Opcode==LocalRaidPackets.StateOpcode).Body);
            var phase2Timers=phase2Frames.Where(f=>f.Opcode==LocalRaidStagePackets.TimerOpcode).Select(f=>ReadTimer(f.Body)).ToArray();
            Check.Equal(raidType==6?2:1,phase2Timers.Length);
            if(raidType==6)Check.Equal(((sbyte)14,99999u,0u,0u),phase2Timers[0]);
            Check.Equal(((sbyte)13,99999u,1_700_000_530u,40u),phase2Timers[^1]);
            Check.Equal(((byte)0,2400u),ReadRemaining(phase2Frames.Single(f=>f.Opcode==LocalRaidStagePackets.RemainingOpcode).Body));
        }
    }

    private static async Task DungeonParticipationProjection()
    {
        await using var s1=new GameSession(8,new IdleExecutor());
        await using var s2=new GameSession(8,new IdleExecutor());
        var p1=new LocalPlayerIdentity(s1,"cloud:1",s1.Id,1,101,1,67,67,1);
        var p2=new LocalPlayerIdentity(s2,"cloud:2",s2.Id,1,102,1,67,67,1);
        var m1=new LocalSharedRaidMember(p1,"P1",2,1,100,1,0,Guid.NewGuid(),1);
        var m2=new LocalSharedRaidMember(p2,"P2",2,1,100,1,0,Guid.NewGuid(),1);
        var raid=new LocalSharedRaid(Guid.NewGuid(),1,67,67,6,LocalRaidPhase.Running,[83,82,67],7,new('A',64),1,p1,[m1,m2]);
        var party=new LocalSharedRaidParty(Guid.NewGuid(),1,raid.RaidId,67,1,p1,[new(p1,0),new(p2,1)],[80,49],0,0,new('A',64),1);
        var startRoom=new LocalDungeonRoom(0,0,100000862,[new(109011200,100,3)]);
        var layout=new LocalDungeonDefinition(100000269,100,0,0,0,startRoom){Rooms=[startRoom],ResourceHash=new('1',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
        var prepared=new LocalRaidDungeonDefinition(6,1,100000269,new('2',64),layout,null);
        var run=new LocalRaidSharedRun(party.PartyId,1,1,p1,Guid.NewGuid(),prepared,123,402,403,LocalDungeonPhase.Ready,
            startRoom,1,true,false,[new(p1,0,LocalRaidSharedMemberLife.Ready),new(p2,1,LocalRaidSharedMemberLife.Ready)],
            ImmutableHashSet<ushort>.Empty,ImmutableHashSet.Create(((byte)0,(byte)0)));
        var scope=new StageExecutionScope(Guid.NewGuid(),1,raid.RaidId,6,1,2,StageRuntimeKernel.SourceIdentity(MakeProgram(6)));
        var fence=new LocalRaidSharedRunFence(raid.RaidId,1,2,party.PartyId,run.RunId,1,scope.SourceIdentity,layout.ResourceHash);

        // 1. Enter -> kindRaw = 1 with occupying UIDs [101, 102]
        var enterEvt=new LocalRaidSharedRuntimeEvent(2,LocalRaidSharedRuntimeEventKind.Enter,run.RunId,p1,null,[]){RunAfter=run,RunsAfter=[run],PhaseGeneration=2};
        var enterPart=ReadParticipation(LocalRaidSharedFrames.Plans(enterEvt,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(1,enterPart.Length);
        Check.Equal(100000269u,enterPart[0].Dungeon);
        Check.Equal((byte)1,enterPart[0].Kind);
        Check.True(enterPart[0].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));

        // A retreat removes the departing UID from the native party vector.
        var partialReturnRun=run with {Members=[new(p1,0,LocalRaidSharedMemberLife.Ready),new(p2,1,LocalRaidSharedMemberLife.Exited)]};
        var partialEvt=new LocalRaidSharedRuntimeEvent(3,LocalRaidSharedRuntimeEventKind.Return,run.RunId,p2,null,[])
            {RunAfter=partialReturnRun,RunsAfter=[partialReturnRun],PhaseGeneration=2};
        var partialPart=ReadParticipation(LocalRaidSharedFrames.Plans(partialEvt,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(1,partialPart.Length);
        Check.Equal((byte)3,partialPart[0].Kind);
        Check.True(partialPart[0].Members.AsSpan().SequenceEqual(new ushort[]{102}));

        // The last member removes their own UID.
        var allExitedRun=run with {Phase=LocalDungeonPhase.Idle,Members=[new(p1,0,LocalRaidSharedMemberLife.Exited),new(p2,1,LocalRaidSharedMemberLife.Exited)]};
        var finalReturnEvt=new LocalRaidSharedRuntimeEvent(4,LocalRaidSharedRuntimeEventKind.Return,run.RunId,p1,null,[])
            {RunAfter=allExitedRun,RunsAfter=[allExitedRun],PhaseGeneration=2};
        var finalPart=ReadParticipation(LocalRaidSharedFrames.Plans(finalReturnEvt,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(1,finalPart.Length);
        Check.Equal((byte)3,finalPart[0].Kind);
        Check.True(finalPart[0].Members.AsSpan().SequenceEqual(new ushort[]{101}));

        // The clear notice is separate from silent removal of the retired party.
        var terminalClearedExited=allExitedRun with {Cleared=true};
        var terminalEvt=new LocalRaidSharedRuntimeEvent(5,LocalRaidSharedRuntimeEventKind.SirocoTerminal,run.RunId,p1,null,[])
        {
            RunAfter=terminalClearedExited,
            RunsAfter=[terminalClearedExited],
            SourceEffects=[new LocalRaidSharedKickEffect(scope,Guid.NewGuid(),new(100000269),StageKickPolicy.NoPenalty,[fence])],
            PhaseGeneration=2
        };
        var clearPart=ReadParticipation(LocalRaidSharedFrames.Plans(terminalEvt,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(2,clearPart.Length);
        Check.Equal((byte)4,clearPart[0].Kind);
        Check.True(clearPart[0].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));
        Check.Equal((byte)0,clearPart[1].Kind);
        Check.True(clearPart[1].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));

        // The source kicks the party out with its member UIDs.
        var kickEvt=new LocalRaidSharedRuntimeEvent(6,LocalRaidSharedRuntimeEventKind.Clock,null,null,null,[])
        {
            RunsAfter=[allExitedRun],
            SourceEffects=[new LocalRaidSharedKickEffect(scope,Guid.NewGuid(),new(100000269),StageKickPolicy.Normal,[fence])],
            PhaseGeneration=2
        };
        var kickPart=ReadParticipation(LocalRaidSharedFrames.Plans(kickEvt,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(1,kickPart.Length);
        Check.Equal((byte)3,kickPart[0].Kind);
        Check.True(kickPart[0].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));

        // Source-triggered returns can retire multiple members of the same run in one clock event.
        var timedReturn=kickEvt with {SourceEffects=[
            new LocalRaidSharedReturnEffect(scope,Guid.NewGuid(),fence,LocalRaidSharedAdmissionRules.Identity(p1),"source-clear-return",1000),
            new LocalRaidSharedReturnEffect(scope,Guid.NewGuid(),fence,LocalRaidSharedAdmissionRules.Identity(p2),"source-clear-return",1000)],
            RunsAfter=[terminalClearedExited]};
        var removals=ReadParticipation(LocalRaidSharedFrames.Plans(timedReturn,null,0).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(1,removals.Length);
        Check.Equal((byte)0,removals[0].Kind);
        Check.True(removals[0].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));

        // A replay removes stale rows first and then silently adds the active party.
        var stageState=new StageExecutionState(scope,1,1000,false,ImmutableDictionary<int,int>.Empty,
            ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty,ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty,[],0);
        var runtime=BuildRuntime(6,raid,[party],stageState,new(scope,[101,102]),
            new(1000,1000,DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),1),
            runs:ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty.Add(party.PartyId,partialReturnRun));
        var currentPart=ReadParticipation(LocalRaidSharedFrames.Current(runtime).Single(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode).Body);
        Check.Equal(2,currentPart.Length);
        Check.Equal(100000269u,currentPart[0].Dungeon);
        Check.Equal((byte)0,currentPart[0].Kind);
        Check.True(currentPart[0].Members.AsSpan().SequenceEqual(new ushort[]{101,102}));
        Check.Equal(100000269u,currentPart[1].Dungeon);
        Check.Equal((byte)2,currentPart[1].Kind);
        Check.True(currentPart[1].Members.AsSpan().SequenceEqual(new ushort[]{101}));

        // A second solo Guide raid on the same connection starts with a stale gate entry.
        var gate=new StageDungeonId(100000387);
        var guideStage=stageState with {Scope=scope with {StageIndex=0},Dungeons=stageState.Dungeons.Add(gate,StageDungeonState.Open)};
        var guide=BuildRuntime(6,raid with {Mode=LocalRaidMode.Guide,Members=[m1]},[],guideStage,new(guideStage.Scope,[101]),
            runtime.Origin);
        foreach(var frames in new[]{LocalRaidSharedFrames.Initial(guide),LocalRaidSharedFrames.Current(guide)})
        {
            var gateRow=frames.Where(f=>f.Opcode==LocalRaidStagePackets.ParticipationOpcode)
                .SelectMany(f=>ReadParticipation(f.Body)).Single(row=>row.Dungeon==100000387);
            Check.Equal((byte)0,gateRow.Kind);
            Check.True(gateRow.Members.AsSpan().SequenceEqual(new ushort[]{101}));
        }
    }

    private static async Task OzmaSanityAndMemberTailProjection()
    {
        await using var s1=new GameSession(8,new IdleExecutor());
        await using var s2=new GameSession(8,new IdleExecutor());
        var p1=new LocalPlayerIdentity(s1,"cloud:1",s1.Id,1,101,1,76,76,1);
        var p2=new LocalPlayerIdentity(s2,"cloud:2",s2.Id,1,102,1,76,76,1);
        var m1=new LocalSharedRaidMember(p1,"OZMA1",2,1,100,1,0,Guid.NewGuid(),1);
        var m2=new LocalSharedRaidMember(p2,"OZMA2",2,1,100,1,0,Guid.NewGuid(),1);
        var raid=new LocalSharedRaid(Guid.NewGuid(),1,76,76,7,LocalRaidPhase.Running,[79,90],7,new('A',64),1,p1,[m1,m2]);
        var scope=new StageExecutionScope(Guid.NewGuid(),1,raid.RaidId,7,1,2,StageRuntimeKernel.SourceIdentity(MakeProgram(7)));

        var sanity=new OzmaSanitySnapshot(scope,"def","pol",1,1000,[101,102],
            ImmutableDictionary<ushort,OzmaSanityMember>.Empty.Add(101,new(100,85)).Add(102,new(110,0)),
            false,null,null,null,ImmutableDictionary<Guid,OzmaSanityReceipt>.Empty);

        // Member Tail RawAC/RawB0/RawB4Bool:
        var memberViews=LocalRaidSharedProjection.Members(raid,sanity);
        Check.Equal((85u,100u,(byte)0),(memberViews[0].Tail.RawAC,memberViews[0].Tail.RawB0,memberViews[0].Tail.RawB4Bool));
        Check.Equal((0u,110u,(byte)1),(memberViews[1].Tail.RawAC,memberViews[1].Tail.RawB0,memberViews[1].Tail.RawB4Bool));

        // Initial, Current, Scene, and Plans with SanityCoinEffect all emit N2066:
        var stageState=new StageExecutionState(scope,1,1000,false,ImmutableDictionary<int,int>.Empty,
            ImmutableDictionary<StageDungeonId,StageDungeonState>.Empty,ImmutableDictionary<StageTimerKey,StagePendingTimer>.Empty,[],0);
        var mech=new LocalRaidMechanicsSnapshot(scope,[101,102],Sanity:sanity)
            {SharedSource=new(scope,1,1000,1_000_000,null,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
        var origin=new LocalRaidRuntimeOrigin(1000,1000,DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),1);
        var runtime=BuildRuntime(7,raid,[],stageState,mech,origin);

        foreach(var snapshotFrames in new[]{LocalRaidSharedFrames.Initial(runtime),LocalRaidSharedFrames.Current(runtime)})
        {
            var sanityRows=ReadSanity(snapshotFrames.Single(f=>f.Opcode==LocalRaidStagePackets.SanityInfoOpcode).Body);
            Check.Equal(2,sanityRows.Length);
            Check.Equal((101u,85u,100u,(byte)0),sanityRows[0]);
            Check.Equal((102u,0u,110u,(byte)1),sanityRows[1]);
        }

        // Scene appends N2066 when Ozma sanity is provided:
        var character=MakeCharacter(101,"OZMA1");
        var account=new LocalAccountSnapshot("cloud:1",s1.Id,1,LocalEntryPhase.TownReady,[character],character);
        var context=new RouteContext(s1,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=76,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
        var room=new LocalDungeonRoom(0,0,100002924,[new(109010898,100,3)]);
        var layout=new LocalDungeonDefinition(100000610,100,0,0,0,room){Rooms=[room],ResourceHash=new('1',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false};
        var run=new LocalRaidSharedRun(Guid.NewGuid(),1,1,p1,Guid.NewGuid(),new(7,1,100000610,new('2',64),layout,null),
            1,402,403,LocalDungeonPhase.Loading,room,1,true,false,[new(p1,0,LocalRaidSharedMemberLife.Loading)],
            ImmutableHashSet<ushort>.Empty,ImmutableHashSet.Create(((byte)0,(byte)0)));
        var sceneFrames=LocalRaidSharedFrames.Scene(run,p1,account,context,entry:true,prepareLoader:true,create:true,sanity,[run]);
        Check.Equal(LocalRaidStagePackets.SanityInfoOpcode,sceneFrames[^1].Opcode);

        // Plans emits N2066 on revival coin sanity recovery:
        var healedSanity=sanity with {Members=sanity.Members.SetItem(102,new(110,50))};
        var healedRuntime=runtime with {Mechanics=mech with {Sanity=healedSanity}};
        var coinEvt=new LocalRaidSharedRuntimeEvent(3,LocalRaidSharedRuntimeEventKind.Revival,run.RunId,p2,null,[])
        {
            SourceEffects=[new LocalRaidSharedSanityCoinEffect(scope,Guid.NewGuid(),Guid.NewGuid(),102,50,new(110,0),new(110,50))],
            PhaseGeneration=2
        };
        var coinSanityRows=ReadSanity(LocalRaidSharedFrames.Plans(coinEvt,run.RunId,1,healedRuntime)
            .Single(f=>f.Opcode==LocalRaidStagePackets.SanityInfoOpcode).Body);
        Check.Equal((102u,50u,110u,(byte)0),coinSanityRows[1]);
    }

    private static async Task Phase2RoutesAndDisconnectNotices()
    {
        // 1. N576 offline notice on MemberDisconnected event & N823 DisconnectInfo wire ID parity with LocalRaidSharedProjection.Id
        await using var s1=new GameSession(8,new SeedExecutor());
        await using var s2=new GameSession(8,new SeedExecutor());
        var p1=new LocalPlayerIdentity(s1,"cloud:1",s1.Id,1,101,1,76,76,1);
        var p2=new LocalPlayerIdentity(s2,"cloud:2",s2.Id,1,102,1,76,76,1);
        var disconnEvt=new LocalRaidSharedRuntimeEvent(8,LocalRaidSharedRuntimeEventKind.MemberDisconnected,null,p2,null,[]){PhaseGeneration=1};
        var disconnFrames=LocalRaidSharedFrames.Plans(disconnEvt,null,0);
        Check.Equal(1,disconnFrames.Length);
        Check.Equal(LocalRaidStagePackets.MemberStateOpcode,disconnFrames[0].Opcode);
        Check.Bytes(LocalRaidStagePackets.MemberState(102,0),disconnFrames[0].Body);

        var sharedRaidForId=new LocalSharedRaid(Guid.NewGuid(),9,76,76,7,LocalRaidPhase.Running,[79,90],7,new('A',64),1,p1,
            [new(p1,"P1",2,1,100,1,0,Guid.NewGuid(),1)]);
        var slotView=new LocalRaidDisconnectedSlotView(sharedRaidForId.RaidId,sharedRaidForId.Index,sharedRaidForId.ChannelId,
            sharedRaidForId.ChannelType,sharedRaidForId.RaidType,245);
        byte[]? n823=LocalRaidModule.TryBuildDisconnectInfo(slotView,7,slotView.ChannelId);
        Check.True(n823 is not null);
        Check.Equal(7,n823!.Length);
        Check.Equal(LocalRaidSharedProjection.Id(sharedRaidForId),BinaryPrimitives.ReadUInt32LittleEndian(n823.AsSpan(0,4)));
        Check.Equal((byte)7,n823[4]);
        Check.Equal((ushort)245,BinaryPrimitives.ReadUInt16LittleEndian(n823.AsSpan(5,2)));
        Check.True(LocalRaidModule.TryBuildDisconnectInfo(slotView,6,slotView.ChannelId) is null,"N823 must not emit on mismatched raid channel type");

        var guideSlot=slotView with {ChannelId=68,ChannelType=68,RaidType=6};
        Check.True(LocalRaidModule.TryBuildDisconnectInfo(guideSlot,6,67) is null);
        Check.True(LocalRaidModule.TryBuildDisconnectInfo(guideSlot,6,68) is not null);
        var ozmaGuideSlot=slotView with {ChannelId=78,ChannelType=78,RaidType=7};
        Check.True(LocalRaidModule.TryBuildDisconnectInfo(ozmaGuideSlot,7,76) is null);
        Check.True(LocalRaidModule.TryBuildDisconnectInfo(ozmaGuideSlot,7,78) is not null);

        // 2. C652 SelectRewardCard and C660 Rejoin routes (including HasShared == false on C660 & C652)
        var players=new LocalPlayerConnections(8);
        var lobbyCatalog=new SingleLobbyCatalog(MakeLobby(7));
        var runtimeSource=new Phase2DeliverySource(7);
        await using var recruiting=new LocalRaidRecruiting(lobbyCatalog,players,8,8,runtimeSource);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new NullLifecycle());
        var entryStore=new MemoryEntryStore();
        var assetStore=new RaidPreyBattleClearFixture.Memory();
        var sharedExec=new LocalRaidSharedPlayerExecutor(entryStore,assetStore,recruiting,new SeedExecutor(),null,lobbyCatalog);
        await using var rejoinSession=new GameSession(8,sharedExec);

        var c1=MakeCharacter(101,"REJOINER",98,1);
        var acc1=new LocalAccountSnapshot("cloud:10",rejoinSession.Id,1,LocalEntryPhase.TownReady,[c1],c1);
        var ch1=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,1,820,200,5)){SelectionGeneration=1};
        entryStore.Accounts[rejoinSession.Id]=acc1;
        assetStore.Account=acc1;
        assetStore.Assets=new(rejoinSession.Id,1,101,0,[]);
        await rejoinSession.SubmitAsync(new SeedStateCommand(acc1,ch1));

        var sent=new List<WirePacket>();
        players.Register(rejoinSession);
        var binding=players.BindAuthenticated(rejoinSession,TransportKind.Game,acc1.Account,76,
            (raw,_,_)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{});
        players.Admit(binding);
        var ctx=new RouteContext(rejoinSession,(raw,_)=>{sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=76,Players=players,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};

        await LocalRaidModule.SendListAsync(new(LocalRaidStatus.List,acc1,null),ctx,5,delivery,default);
        Check.True(sent.Any(p=>p.Opcode==LocalRaidPackets.ListOpcode));

        var sharedModule=new LocalRaidSharedModule(recruiting,delivery,
            new LocalRaidSharedAdmissionCoordinator(recruiting,entryStore,assetStore,new NullAdmissionStore(),8),
            new LocalRaidSharedRevivalCoordinator(recruiting,entryStore,assetStore,8));
        var routes=sharedModule.Routes(LocalRaidModule.Routes([],delivery)).ToDictionary(r=>r.Key.Opcode,r=>r.Value);

        // Malformed C652 & C660 throw ProtocolException before touching state:
        await Check.ThrowsAsync<ProtocolException>(async()=>await routes[652].HandleAsync(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,652,1,false,[1],[]),ctx,default));
        await Check.ThrowsAsync<ProtocolException>(async()=>await routes[660].HandleAsync(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,660,2,false,[1,2,3],[]),ctx,default));

        // Valid C652 returns Accepted() even when HasShared == false:
        sent.Clear();
        await routes[652].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,652,10,false,[0,2],[]),ctx,default);
        Check.Bytes(LocalRaidPackets.Accepted(),sent.Single(p=>p.Class==1&&p.Opcode==652).Body);

        // Valid C660 when HasShared == false invokes RejoinRuntimeAsync and replies Rejected(3) when no slot exists:
        sent.Clear();
        byte[] rejoinReq=new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(rejoinReq,LocalRaidPackets.ComposeId(1,76,0));
        await routes[660].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,660,11,false,rejoinReq,[]),ctx,default);
        Check.Bytes(LocalRaidPackets.Rejected(3),sent.Single(p=>p.Class==1&&p.Opcode==660).Body);

        // 3. C658 during phase break calls SkipPhaseBreakAsync and sends friendly Chinese announcement when rejected,
        //    and C39 in Siroco Guide coffin (100000411/412/413) accepts uint32 actorKey into SirocoTerminalInput:
        var sirocoLobby=MakeLobby(6);
        var sirocoCatalog=new SingleLobbyCatalog(sirocoLobby);
        var sirocoSource=new Phase2DeliverySource(6);
        await using var sirocoRecruiting=new LocalRaidRecruiting(sirocoCatalog,players,8,8,sirocoSource);
        await using var sirocoDelivery=new LocalRaidRecruitDelivery(players,sirocoRecruiting,new NullLifecycle());
        var sirocoSharedExec=new LocalRaidSharedPlayerExecutor(entryStore,assetStore,sirocoRecruiting,new SeedExecutor(),null,sirocoCatalog);
        await using var sirocoSession=new GameSession(8,sirocoSharedExec);
        var sc=MakeCharacter(201,"SIROCOLEADER",83,1);
        var sAcc=new LocalAccountSnapshot("cloud:11",sirocoSession.Id,1,LocalEntryPhase.TownReady,[sc],sc);
        var sChRecruit=new LocalChannelState(LocalChannelKind.Siroco,true,sirocoLobby.RecruitingPoint){SelectionGeneration=1};
        entryStore.Accounts[sirocoSession.Id]=sAcc;
        var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        var sAssets=new LocalAssetsSnapshot(sirocoSession.Id,1,201,0,[])
            {Items=[new(Guid.NewGuid(),ticket,5,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
        assetStore.Account=sAcc;assetStore.Assets=sAssets;
        await sirocoSession.SubmitAsync(new SeedStateCommand(sAcc,sChRecruit));

        var sSent=new List<WirePacket>();
        players.Register(sirocoSession);
        players.Admit(players.BindAuthenticated(sirocoSession,TransportKind.Game,sAcc.Account,67,
            (raw,_,_)=>{sSent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{}));
        players.TryGetIdentity(sirocoSession,out var sIdentity);
        var sCtx=new RouteContext(sirocoSession,(raw,_)=>{sSent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=67,Players=players,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};

        Check.Equal(LocalRaidRecruitStatus.Created,(await sirocoRecruiting.CreateAsync(sIdentity,new(6,[83,82],0,0,0,7))).Status);
        Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await sirocoRecruiting.ManageAsync(sIdentity,new(0,201,1,true))).Status);
        var sCh=new LocalChannelState(LocalChannelKind.Siroco,true,sirocoLobby.WaitingPoint){SelectionGeneration=1};
        await sirocoSession.SubmitAsync(new SeedStateCommand(sAcc,sCh));
        players.TryGetIdentity(sirocoSession,out sIdentity);
        var reserved=await sirocoRecruiting.ReserveRuntimeAsync(sIdentity,Guid.NewGuid());
        var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation!.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,
            reserved.Reservation.Program,reserved.Reservation.InitializationImage,[new(sIdentity,sAcc,sAssets,sCh)]);
        using var admWrite=new DummyAdmissionWrite(req);
        var activated=await sirocoRecruiting.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,admWrite));

        var sirocoModule=new LocalRaidSharedModule(sirocoRecruiting,sirocoDelivery,
            new LocalRaidSharedAdmissionCoordinator(sirocoRecruiting,entryStore,assetStore,new NullAdmissionStore(),8),
            new LocalRaidSharedRevivalCoordinator(sirocoRecruiting,entryStore,assetStore,8));
        var baseSirocoRoutes=LocalRaidModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,39),new NoopHandler())],sirocoDelivery);
        var sRoutes=sirocoModule.Routes(baseSirocoRoutes).ToDictionary(r=>r.Key.Opcode,r=>r.Value);

        // Advance phase 0 to cleared intermission with settled phase 0 so SettlementGate is open:
        sirocoSource.ClearPhase0OnClock=true;
        sirocoSource.Tick+=1000;
        var clearedClock=await sirocoRecruiting.AdvanceRuntimeClockAsync(activated.Runtime!.RaidId);
        Check.True(clearedClock.Runtime!.Stage.Cleared);
        var dummyRewardCat=new DummyRewardCatalog(6,clearedClock.Runtime.Reservation.Program.Source);
        var rewardReq=new LocalRaidRewardCompletionRequest(clearedClock.Runtime,0);
        using var rewardPrep=new DummyPreparedCompletion(LocalRaidRewardRules.Complete(rewardReq,dummyRewardCat));
        await sirocoRecruiting.ConfirmRuntimeRewardAsync(clearedClock.Runtime.RaidId,LocalRaidSharedCommittedReward.Commit(rewardReq,dummyRewardCat,rewardPrep));

        sSent.Clear();
        await sRoutes[658].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,658,20,false,[],[]),sCtx,default);
        Check.True(sSent.Any(p=>p.Class==1&&p.Opcode==658));
        if(sSent.Single(p=>p.Class==1&&p.Opcode==658).Body[0]==0)
            Check.True(sSent.Any(p=>p.Class==0&&p.Opcode==LocalServerNoticePackets.Opcode));

        // Transition to Phase 2 and select/enter Siroco guide coffin 100000411 -> verify C39 routes to SirocoTerminalInput even with 32-bit ActorKey > 65535:
        if(sirocoRecruiting.Snapshot.Runtimes[activated.Runtime.RaidId].Stage.Scope.StageIndex==0)
        {
            sirocoSource.AdvanceToPhase2OnClock=true;
            sirocoSource.Tick=500_000;
            await sirocoRecruiting.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
        }
        var selOutcome=(LocalRaidSharedForwardOutcome)(await sirocoSession.SubmitAsync(
            new LocalRaidSharedForwardCommand(new LocalRaidSharedSelectInput(activated.Runtime.RaidId,activated.Runtime.Generation,100000411,21)))).Outcome!;
        Check.Equal(LocalRaidSharedRuntimeStatus.Selected,selOutcome.Shared.Result);
        var coffinRun=selOutcome.Shared.Run!;
        LocalRaidSharedRunFence MakeFence(LocalRaidSharedRuntime rt,LocalRaidSharedRun r)
            =>new(rt.RaidId,rt.Generation,rt.Stage.Scope.PhaseGeneration,r.PartyId,r.RunId,r.RoomGeneration,rt.Stage.Scope.SourceIdentity,r.Prepared.Layout.ResourceHash);
        var entOutcome=(LocalRaidSharedForwardOutcome)(await sirocoSession.SubmitAsync(
            new LocalRaidSharedForwardCommand(new LocalRaidSharedEnterInput(MakeFence(selOutcome.Shared.Runtime!,coffinRun),22)))).Outcome!;
        Check.Equal(LocalRaidSharedRuntimeStatus.Entered,entOutcome.Shared.Result);
        var lddOutcome=(LocalRaidSharedForwardOutcome)(await sirocoSession.SubmitAsync(
            new LocalRaidSharedForwardCommand(new LocalRaidSharedLoadedInput(MakeFence(entOutcome.Shared.Runtime!,entOutcome.Shared.Run!),23)))).Outcome!;
        Check.Equal(LocalRaidSharedRuntimeStatus.Loaded,lddOutcome.Shared.Result);

        byte[] c39Body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(c39Body.AsSpan(0,4),70001u); // > ushort.MaxValue!
        BinaryPrimitives.WriteUInt16LittleEndian(c39Body.AsSpan(4,2),201);
        var c39Result=await sRoutes[39].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,39,24,false,c39Body,[]),sCtx,default);
        Check.True(c39Result.Detail!="The reported actor exceeds this static scene's native identity width"
            &&c39Result.Outcome!="OK",
            "Guide coffin 100000411 C39 must dispatch into LocalRaidSharedSirocoTerminalInput instead of static ushort width rejection");

        await players.DisposeAsync();
    }

    private static async Task SettlementRewardAndFailureDelivery()
    {
        var players=new LocalPlayerConnections(8);
        var lobby=MakeLobby(7);
        var lobbyCatalog=new SingleLobbyCatalog(lobby);
        var source=new Phase2DeliverySource(7);
        await using var recruiting=new LocalRaidRecruiting(lobbyCatalog,players,8,8,source);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new NullLifecycle());
        var entryStore=new MemoryEntryStore();

        async Task<(GameSession Session,LocalPlayerIdentity Identity,List<WirePacket> Frames,RouteContext Context,RaidPreyBattleClearFixture.Memory Assets)> AddMember(ushort uid,string name,int idx,bool activateDelivery=true)
        {
            var memberAssets=new RaidPreyBattleClearFixture.Memory();
            var exec=new LocalRaidSharedPlayerExecutor(entryStore,memberAssets,recruiting,
                new LocalRaidExecutor(entryStore,lobbyCatalog,new SeedExecutor(),null,recruiting),null,lobbyCatalog);
            var session=new GameSession(8,exec);
            var c=MakeCharacter(uid,name,98,1);
            var acc=new LocalAccountSnapshot("cloud:"+idx,session.Id,1,LocalEntryPhase.TownReady,[c],c);
            var ch=new LocalChannelState(LocalChannelKind.Ozma,true,lobby.RecruitingPoint){SelectionGeneration=1};
            entryStore.Accounts[session.Id]=acc;
            var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
            memberAssets.Account=acc;
            memberAssets.Assets=new(session.Id,1,uid,0,[]){Items=[new(Guid.NewGuid(),ticket,5,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
            await session.SubmitAsync(new SeedStateCommand(acc,ch));
            var frames=new List<WirePacket>();
            players.Register(session);
            players.Admit(players.BindAuthenticated(session,TransportKind.Game,acc.Account,76,
                (raw,_,_)=>{lock(frames)frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{}));
            players.TryGetIdentity(session,out var id);
            var ctx=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                {ChannelId=76,Players=players,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
            if(activateDelivery)
                await delivery.Routes([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1),new NoopHandler())])
                    .Single().Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1,0,false,[],[]),ctx,default);
            return(session,id,frames,ctx,memberAssets);
        }

        static async Task WaitFor(Func<bool> pred,string msg,long presentationMs=0)
        {
            long end=Environment.TickCount64+presentationMs+1500;
            while(!pred()){if(Environment.TickCount64>end)throw new InvalidOperationException(msg);await Task.Delay(10);}
        }

        var (leaderSession,leaderId,leaderFrames,_,_)=await AddMember(101,"LEADER",1);
        var (peerSession,peerId,peerFrames,peerCtx,_)=await AddMember(102,"PEER",2,activateDelivery:false);
        try
        {
            Check.Equal(LocalRaidRecruitStatus.Created,(await recruiting.CreateAsync(leaderId,new(7,[79,90],0,0,0,7))).Status);
            Check.Equal(LocalRaidRecruitStatus.Applied,(await recruiting.ApplyAsync(peerId,leaderId.Uid,1,2)).Status);
            Check.Equal(LocalRaidRecruitStatus.Approved,(await recruiting.ApproveAsync(leaderId,peerId.Uid)).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await recruiting.ManageAsync(leaderId,new(0,101,1,true))).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await recruiting.ManageAsync(leaderId,new(0,102,1,true))).Status);
            foreach(var s in new[]{leaderSession,peerSession})
            {
                var acc=s.Snapshot.Get<LocalAccountSnapshot>()!;
                await s.SubmitAsync(new SeedStateCommand(acc,new LocalChannelState(LocalChannelKind.Ozma,true,lobby.WaitingPoint){SelectionGeneration=1}));
            }
            players.TryGetIdentity(leaderSession,out leaderId);
            players.TryGetIdentity(peerSession,out peerId);
            var reserved=await recruiting.ReserveRuntimeAsync(leaderId,Guid.NewGuid());
            var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
            var admMembers=reserved.Reservation!.Raid.Members.Select(m=>
            {
                var acc=m.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var ch=m.Identity.Session.Snapshot.Get<LocalChannelState>()!;
                var stk=new LocalAssetsSnapshot(m.Identity.OwnerGuid,m.Identity.Epoch,m.Identity.Uid,0,[])
                    {Items=[new(Guid.NewGuid(),ticket,5,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
                return new LocalRaidSharedAdmissionMember(m.Identity,acc,stk,ch);
            }).ToImmutableArray();
            var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,
                reserved.Reservation.Program,reserved.Reservation.InitializationImage,admMembers);
            using var admWrite=new DummyAdmissionWrite(req);
            var activated=await recruiting.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,admWrite));
            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Any(p=>p.Opcode==574);},"initial state missing");
            lock(leaderFrames)leaderFrames.Clear();

            // 1. Settle Phase 0 -> delivers one N588 and split N587 lists for the party card and individual item:
            source.ClearPhase0OnClock=true;
            source.Tick=130_000; // 120s after StartedAtTick=10_000
            var p0Cleared=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime!.RaidId);
            var rewardCatalog=new DummyRewardCatalog(7,p0Cleared.Runtime!.Reservation.Program.Source);
            var p0Req=new LocalRaidRewardCompletionRequest(p0Cleared.Runtime,0);
            var p0Completion=LocalRaidRewardRules.Complete(p0Req,rewardCatalog);
            using var p0Prep=new DummyPreparedCompletion(p0Completion);
            await recruiting.ConfirmRuntimeRewardAsync(p0Cleared.Runtime.RaidId,LocalRaidSharedCommittedReward.Commit(p0Req,rewardCatalog,p0Prep));

            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Any(p=>p.Opcode==588)&&leaderFrames.Count(p=>p.Opcode==587)==2;},"Phase0 N588+N587 missing");
            WirePacket result0;
            WirePacket[] rewards0;
            lock(leaderFrames)
            {
                result0=leaderFrames.Single(p=>p.Opcode==588);
                rewards0=leaderFrames.Where(p=>p.Opcode==587).ToArray();
                leaderFrames.Clear();
            }
            Check.Equal((byte)0,result0.Body[0]);
            Check.Equal((byte)0,result0.Body[1]);
            Check.Equal(120u,BinaryPrimitives.ReadUInt32LittleEndian(result0.Body.AsSpan(2,4)));

            Check.Equal(2,rewards0.Length);
            ReadReward(rewards0[0],0,490021380,1,1);
            ReadReward(rewards0[1],3,490021193,50,0);
            static void ReadReward(WirePacket packet,byte channel,uint template,ushort count,byte gold)
            {
                var reader=new PacketReader(packet.Body);
                Check.Equal(channel,reader.U8());
                Check.Equal((byte)2,reader.U8());
                foreach(var (uid,slot,name) in new[]{(101,0,"LEADER"),(102,1,"PEER")})
                {
                    Check.Equal((ushort)uid,reader.U16());
                    Check.Equal((byte)slot,reader.U8());
                    Check.Bytes(LocalEntryPackets.EncodeCharacterName(name),reader.Block(255).ToArray());
                    Check.Equal((byte)0,reader.U8());
                    Check.Equal((byte)1,reader.U8());
                    Check.Equal((byte)0,reader.U8());
                    Check.Equal(template,reader.U32());
                    Check.Equal(count,reader.U16());
                    Check.Equal(gold,reader.U8());
                    Check.Equal(0u,reader.U32());
                    Check.Equal(0u,reader.U32());
                }
                reader.End();
            }

            // Repeated Publish() does not duplicate Phase 0 popup:
            delivery.Publish();
            await Task.Delay(50);
            lock(leaderFrames)Check.True(!leaderFrames.Any(p=>p.Opcode is 587 or 588),"Duplicate Phase 0 N588/N587 sent");

            // 2. Advance to Phase 2; peer activates delivery catchup now -> peer must NOT receive stale Phase 0 N588/N587 popup!
            source.AdvanceToPhase2OnClock=true;
            source.Tick=500_000;
            await recruiting.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
            await delivery.Routes([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1),new NoopHandler())])
                .Single().Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1,0,false,[],[]),peerCtx,default);
            await WaitFor(()=>{lock(peerFrames)return peerFrames.Any(p=>p.Opcode==574&&p.Body.AsSpan().SequenceEqual(new byte[]{2,1}));},"Peer Phase 2 catchup missing");
            lock(peerFrames)
            {
                Check.True(!peerFrames.Any(p=>p.Opcode is 587 or 588),"Catchup recipient in Phase 2 received stale Phase 0 reward popup");
                peerFrames.Clear();
            }
            lock(leaderFrames)leaderFrames.Clear();

            // 3. Final result and party card must both precede N578 Removed.
            source.ClearFinalPhaseOnClock=true;
            source.Tick=685_000; // 185s into Phase 2
            var p1Cleared=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
            Check.Equal(LocalRaidSharedRuntimePhase.Ended,p1Cleared.Runtime!.Phase);
            var p1Req=new LocalRaidRewardCompletionRequest(p1Cleared.Runtime,1);
            using var p1Prep=new DummyPreparedCompletion(LocalRaidRewardRules.Complete(p1Req,rewardCatalog));
            await recruiting.ConfirmRuntimeRewardAsync(p1Cleared.Runtime.RaidId,LocalRaidSharedCommittedReward.Commit(p1Req,rewardCatalog,p1Prep));

            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Any(p=>p.Opcode==587)&&leaderFrames.Any(p=>p.Opcode==578&&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4,4))==1);},
                "Phase 2 final N587 and N578 Removed missing",(long)LocalRaidRecruitDelivery.GuideTerminalRemoveDelay.TotalMilliseconds);
            lock(leaderFrames)
            {
                int idx588=leaderFrames.FindIndex(p=>p.Opcode==588);
                int idx587=leaderFrames.FindIndex(p=>p.Opcode==587);
                int idxRemoved=leaderFrames.FindIndex(p=>p.Opcode==578&&BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4,4))==1);
                Check.True(idx588>=0&&idx587>idx588&&idxRemoved>idx587,"Final N588+N587 must precede N578 Removed so client Raid object is still alive");
                Check.Equal((byte)0,leaderFrames[idx588].Body[0]);
                Check.Equal((byte)1,leaderFrames[idx588].Body[1]);
                Check.Equal(185u,BinaryPrimitives.ReadUInt32LittleEndian(leaderFrames[idx588].Body.AsSpan(2,4)));
            }

            // 4. Failed terminal raid emits N588(1, stageIndex, elapsedSeconds):
            var failRuntime=p1Cleared.Runtime with
            {
                CompletedPhases=ImmutableDictionary<byte,LocalRaidSharedPhaseCompletion>.Empty,
                SettledRewardPhases=ImmutableDictionary<byte,string>.Empty,
                SettledCompletions=ImmutableDictionary<byte,LocalRaidRewardCompletion>.Empty
            };
            var failFrame=LocalRaidSharedFrames.FailureFrame(failRuntime);
            Check.Equal(LocalRaidStagePackets.ResultOpcode,failFrame.Opcode);
            Check.Equal((byte)1,failFrame.Body[0]);
            Check.Equal((byte)1,failFrame.Body[1]);
            Check.Equal(185u,BinaryPrimitives.ReadUInt32LittleEndian(failFrame.Body.AsSpan(2,4)));
        }
        finally
        {
            await delivery.DisposeAsync();
            await players.DisposeAsync();
            await leaderSession.DisposeAsync();
            await peerSession.DisposeAsync();
        }
    }

    private static async Task CoalescedSettlementAfterBreak(byte raidType)
    {
        var lobby=MakeLobby(raidType);
        byte channel=raidType==7?(byte)76:(byte)67;
        var kind=raidType==7?LocalChannelKind.Ozma:LocalChannelKind.Siroco;
        var lobbyCatalog=new SingleLobbyCatalog(lobby);
        var source=new Phase2DeliverySource(raidType);
        var players=new LocalPlayerConnections(8);
        await using var recruiting=new LocalRaidRecruiting(lobbyCatalog,players,8,8,source);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new NullLifecycle());
        var entryStore=new MemoryEntryStore();

        var memberAssets=new RaidPreyBattleClearFixture.Memory();
        var exec=new LocalRaidSharedPlayerExecutor(entryStore,memberAssets,recruiting,
            new LocalRaidExecutor(entryStore,lobbyCatalog,new SeedExecutor(),null,recruiting),null,lobbyCatalog);
        var leaderSession=new GameSession(8,exec);
        var c=MakeCharacter(101,"LEADER",98,1);
        var acc=new LocalAccountSnapshot("cloud:1",leaderSession.Id,1,LocalEntryPhase.TownReady,[c],c);
        var ch=new LocalChannelState(kind,true,lobby.RecruitingPoint){SelectionGeneration=1};
        entryStore.Accounts[leaderSession.Id]=acc;
        var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        memberAssets.Account=acc;
        memberAssets.Assets=new(leaderSession.Id,1,101,0,[]){Items=[new(Guid.NewGuid(),ticket,5,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
        await leaderSession.SubmitAsync(new SeedStateCommand(acc,ch));
        var leaderFrames=new List<WirePacket>();
        players.Register(leaderSession);
        players.Admit(players.BindAuthenticated(leaderSession,TransportKind.Game,acc.Account,channel,
            (raw,_,_)=>{lock(leaderFrames)leaderFrames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{}));
        players.TryGetIdentity(leaderSession,out var leaderId);
        var ctx=new RouteContext(leaderSession,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=channel,Players=players,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
        await delivery.Routes([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1),new NoopHandler())])
            .Single().Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1,0,false,[],[]),ctx,default);

        static async Task WaitFor(Func<bool> pred,string msg)
        {
            long end=Environment.TickCount64+1500;
            while(!pred()){if(Environment.TickCount64>end)throw new InvalidOperationException(msg);await Task.Delay(10);}
        }

        try
        {
            Check.Equal(LocalRaidRecruitStatus.Created,(await recruiting.CreateAsync(leaderId,new(raidType,[79,90],0,0,0,raidType))).Status);
            Check.Equal(LocalRaidRecruitStatus.GroupChanged,(await recruiting.ManageAsync(leaderId,new(0,101,1,true))).Status);
            var waitingCh=new LocalChannelState(kind,true,lobby.WaitingPoint){SelectionGeneration=1};
            await leaderSession.SubmitAsync(new SeedStateCommand(acc,waitingCh));
            players.TryGetIdentity(leaderSession,out leaderId);
            var reserved=await recruiting.ReserveRuntimeAsync(leaderId,Guid.NewGuid());
            Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,reserved.Result);
            Check.Equal(1,reserved.Reservation!.Parties.Length);
            Check.Equal((byte)1,reserved.Reservation.Parties[0].GroupNumber);
            var admMembers=reserved.Reservation.Raid.Members.Select(m=>new LocalRaidSharedAdmissionMember(m.Identity,acc,memberAssets.Assets,waitingCh)).ToImmutableArray();
            var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,
                reserved.Reservation.Program,reserved.Reservation.InitializationImage,admMembers);
            using var admWrite=new DummyAdmissionWrite(req);
            var activated=await recruiting.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,admWrite));
            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Any(p=>p.Opcode==574);},"initial state missing");
            lock(leaderFrames)leaderFrames.Clear();

            source.ClearPhase0OnClock=true;
            source.Tick=130_000;
            var p0Cleared=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime!.RaidId);
            var rewardCatalog=new DummyRewardCatalog(raidType,p0Cleared.Runtime!.Reservation.Program.Source);
            var p0Req=new LocalRaidRewardCompletionRequest(p0Cleared.Runtime,0);
            var p0Completion=LocalRaidRewardRules.Complete(p0Req,rewardCatalog);
            using var p0Prep=new DummyPreparedCompletion(p0Completion);
            await recruiting.ConfirmRuntimeRewardAsync(p0Cleared.Runtime.RaidId,LocalRaidSharedCommittedReward.Commit(p0Req,rewardCatalog,p0Prep));
            // Everyone is back in town. An ordinary clock poll must preserve the entire rest window.
            long due=p0Cleared.Runtime.Mechanics.SharedSource!.NextPhaseAtTick!.Value;
            source.Tick=due-1;
            var resting=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
            Check.Equal((byte)0,resting.Runtime!.Stage.Scope.StageIndex);
            Check.Equal(due,resting.Runtime.Mechanics.SharedSource!.NextPhaseAtTick!.Value);
            source.AdvanceToPhase2OnClock=true;
            source.Tick=due;
            var p2=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime.RaidId);
            Check.Equal((byte)1,p2.Runtime!.Stage.Scope.StageIndex);

            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Count(p=>p.Opcode==587)==2&&leaderFrames.Any(p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,1}));},"coalesced phase0 settlement + phase2 N574 missing");
            lock(leaderFrames)
            {
                int idx588=leaderFrames.FindIndex(p=>p.Opcode==588);
                int idx587=leaderFrames.FindIndex(p=>p.Opcode==587);
                int idx574Phase2=leaderFrames.FindIndex(p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,1}));
                Check.Equal(1,leaderFrames.Count(p=>p.Opcode==588));
                var lists=leaderFrames.Where(p=>p.Opcode==587).ToArray();
                Check.Equal(2,lists.Length);
                Check.Equal((byte)0,lists[0].Body[0]);
                Check.Equal((byte)3,lists[1].Body[0]);
                int lastCard=leaderFrames.FindLastIndex(p=>p.Opcode==587);
                Check.True(idx588>=0&&idx587>idx588&&lastCard>idx587,"Both reward lists must follow the result");
                if(raidType==7)
                {
                    // Ozma restores the town first. A phase reset after N587 would clear the reward panel.
                    int banner=leaderFrames.FindIndex(idx588+1,p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{3,0}));
                    int panel=leaderFrames.FindIndex(idx588+1,p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{4,0}));
                    Check.True(idx574Phase2>=0&&idx574Phase2<idx588&&idx588<banner&&banner<panel&&panel<idx587,
                        "Ozma requires the phase reset before the town banner, panel and both lists");
                    Check.Equal(idx574Phase2,leaderFrames.FindLastIndex(p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{2,1})));
                }
                else Check.True(idx574Phase2>lastCard,"Siroco must finish both reward lists before phase two");
            }
        }
        finally
        {
            await delivery.DisposeAsync();
            await players.DisposeAsync();
            await leaderSession.DisposeAsync();
        }
    }

    private static async Task OzmaGuideSettlementSplitsChannelsAndWaitsForTownRestoration()
    {
        var players=new LocalPlayerConnections(8);
        var lobby=MakeLobby(7) with {ChannelType=78,HasSingleCost=true,SingleEntryCosts=[new(501,1)]};
        var lobbyCatalog=new SingleLobbyCatalog(lobby);
        var source=new Phase2DeliverySource(7,LocalRaidMode.Guide);
        await using var recruiting=new LocalRaidRecruiting(lobbyCatalog,players,8,8,source);
        await using var delivery=new LocalRaidRecruitDelivery(players,recruiting,new NullLifecycle());
        var entryStore=new MemoryEntryStore();

        var memberAssets=new RaidPreyBattleClearFixture.Memory();
        var exec=new LocalRaidSharedPlayerExecutor(entryStore,memberAssets,recruiting,
            new LocalRaidExecutor(entryStore,lobbyCatalog,new SeedExecutor(),null,recruiting),null,lobbyCatalog);
        var leaderSession=new GameSession(8,exec);
        var c=MakeCharacter(101,"LEADER",98,1);
        var acc=new LocalAccountSnapshot("cloud:1",leaderSession.Id,1,LocalEntryPhase.TownReady,[c],c);
        var ch=new LocalChannelState(LocalChannelKind.OzmaGuide,true,lobby.RecruitingPoint){SelectionGeneration=1};
        entryStore.Accounts[leaderSession.Id]=acc;
        var ticket=new LocalItemTemplate(501,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new('C',64));
        memberAssets.Account=acc;
        memberAssets.Assets=new(leaderSession.Id,1,101,0,[]){Items=[new(Guid.NewGuid(),ticket,5,0,57,new(0,0),new byte[119].ToImmutableArray(),[])]};
        await leaderSession.SubmitAsync(new SeedStateCommand(acc,ch));
        var leaderFrames=new List<WirePacket>();
        players.Register(leaderSession);
        players.Admit(players.BindAuthenticated(leaderSession,TransportKind.Game,acc.Account,78,
            (raw,_,_)=>{lock(leaderFrames)leaderFrames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},()=>{}));
        players.TryGetIdentity(leaderSession,out var leaderId);
        var ctx=new RouteContext(leaderSession,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=78,Players=players,NativeChannelInformation=true,NativePartyNotices=true,NativeTownProfile140=true};
        await delivery.Routes([new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,1),new NoopHandler())])
            .Single().Value.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1,0,false,[],[]),ctx,default);

        static async Task WaitFor(Func<bool> pred,string msg)
        {
            long end=Environment.TickCount64+1500;
            while(!pred()){if(Environment.TickCount64>end)throw new InvalidOperationException(msg);await Task.Delay(10);}
        }

        try
        {
            Check.Equal(LocalRaidRecruitStatus.Created,(await recruiting.CreateAsync(leaderId,new(7,[79,90],1,0,0,7))).Status);
            var waitingCh=new LocalChannelState(LocalChannelKind.OzmaGuide,true,lobby.WaitingPoint){SelectionGeneration=1};
            await leaderSession.SubmitAsync(new SeedStateCommand(acc,waitingCh));
            players.TryGetIdentity(leaderSession,out leaderId);
            var reserved=await recruiting.ReserveRuntimeAsync(leaderId,Guid.NewGuid());
            var admMembers=reserved.Reservation!.Raid.Members.Select(m=>new LocalRaidSharedAdmissionMember(m.Identity,acc,memberAssets.Assets,waitingCh)).ToImmutableArray();
            var req=new LocalRaidSharedAdmissionRequest(reserved.Reservation.Raid,reserved.Reservation.Parties,reserved.Reservation.Lobby,
                reserved.Reservation.Program,reserved.Reservation.InitializationImage,admMembers);
            using var admWrite=new DummyAdmissionWrite(req);
            var activated=await recruiting.FinalizeRuntimeAsync(reserved.Reservation.ReservationId,LocalRaidSharedCommittedAdmission.Commit(req,admWrite));
            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Any(p=>p.Opcode==574);},"initial state missing");
            lock(leaderFrames)leaderFrames.Clear();

            // Simulate Phase 0 clear + reward settlement while client still awaits town restoration (Restored=false):
            var pendingRecovery=LocalRaidSharedTownRecovery.Create(leaderSession.Snapshot.Get<LocalRaidSharedPlayerProjection>()!,Guid.NewGuid(),acc.Selected!.Revision,lobby.WaitingPoint);
            await leaderSession.SubmitAsync(new SeedStateCommand(pendingRecovery,new LocalDungeonState(acc.OwnerGuid,acc.Epoch,101,LocalDungeonPhase.Idle,0,[],null,0)));
            source.ClearPhase0OnClock=true;
            source.Tick=130_000;
            var p0Cleared=await recruiting.AdvanceRuntimeClockAsync(activated.Runtime!.RaidId);
            var rewardCatalog=new DummyRewardCatalog(7,p0Cleared.Runtime!.Reservation.Program.Source,LocalRaidMode.Guide);
            var p0Req=new LocalRaidRewardCompletionRequest(p0Cleared.Runtime,0);
            var p0Completion=LocalRaidRewardRules.Complete(p0Req,rewardCatalog);
            Check.True(!p0Completion.Members.Single().Reward.GrantChannels.IsDefaultOrEmpty,"Ozma Guide must record GrantChannels");
            using var p0Prep=new DummyPreparedCompletion(p0Completion);
            await recruiting.ConfirmRuntimeRewardAsync(p0Cleared.Runtime.RaidId,LocalRaidSharedCommittedReward.Commit(p0Req,rewardCatalog,p0Prep));

            // While Restored=false, delivery must withhold N588/N587:
            delivery.Publish();
            await Task.Delay(80);
            lock(leaderFrames)Check.True(!leaderFrames.Any(p=>p.Opcode is 587 or 588),"Ozma Guide must withhold N588/N587 until town restoration completes");

            // Once client completes C35 town restoration (Restored=true), delivery sends N588 + N587(0 party_card) + N587(3 squad_item):
            await leaderSession.SubmitAsync(new SeedStateCommand(pendingRecovery.Confirm()));
            delivery.Publish();
            await WaitFor(()=>{lock(leaderFrames)return leaderFrames.Count(p=>p.Opcode==587)==2&&leaderFrames.Any(p=>p.Opcode==588);},"Ozma Guide N588 + split N587(0/3) missing");
            lock(leaderFrames)
            {
                int resultIdx=leaderFrames.FindIndex(p=>p.Opcode==588);
                int bannerStateIdx=leaderFrames.FindIndex(resultIdx+1,p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{3,0}));
                int panelStateIdx=leaderFrames.FindIndex(Math.Max(bannerStateIdx+1,0),p=>p.Opcode==574&&p.Body.SequenceEqual(new byte[]{4,0}));
                int firstCardIdx=leaderFrames.FindIndex(Math.Max(panelStateIdx+1,0),p=>p.Opcode==587);
                Check.True(resultIdx>=0&&bannerStateIdx>resultIdx&&panelStateIdx>bannerStateIdx&&firstCardIdx>panelStateIdx,
                    "Guide settlement must sequence N588 -> N574(3,0) -> N574(4,0) -> N587");
                var lists=leaderFrames.Where(p=>p.Opcode==587).ToArray();
                Check.Equal((byte)0,lists[0].Body[0]);
                Check.Equal((byte)3,lists[1].Body[0]);
            }
        }
        finally
        {
            await delivery.DisposeAsync();
            await players.DisposeAsync();
            await leaderSession.DisposeAsync();
        }
    }

    private sealed class NoopHandler:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken cancellationToken)
            =>ValueTask.FromResult(new RouteResult("OK"));
    }

    private sealed class NullLifecycle:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }

    private sealed class SingleLobbyCatalog(LocalRaidLobbyDefinition def):ILocalRaidLobbyCatalog
    {
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies=>[def];
        public LocalRaidLobbyDefinition? Get(byte raidType)=>raidType==def.RaidType?def:null;
    }

    private sealed class MemoryEntryStore:ILocalEntryStore
    {
        public readonly Dictionary<Guid,LocalAccountSnapshot> Accounts=[];
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid sessionId,long expectedEpoch,CancellationToken token)
            =>Task.FromResult(Accounts[sessionId]);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid sessionId,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint appearance,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot proposed,bool release,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid sessionId,CancellationToken token)=>Task.CompletedTask;
    }

    private sealed class NullAdmissionStore:ILocalRaidSharedAdmissionStore
    {
        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
            =>throw new NotSupportedException();
        public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request,CancellationToken token)
            =>Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);
    }

    private sealed class DummyAdmissionWrite(LocalRaidSharedAdmissionRequest req):IPreparedLocalRaidSharedAdmissionWrite
    {
        public LocalRaidSharedAdmissionReceipt Receipt {get;}=LocalRaidSharedAdmissionRules.Plan(req).Receipt;
        public bool Replay=>false;
        public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members=>[];
        public void Commit(){}
        public void Dispose(){}
    }

    private sealed class DummyPreparedCompletion(LocalRaidRewardCompletion completion):IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion=>completion;
        public bool Replay=>false;
        public void Commit(){}
        public void Dispose(){}
    }

    private sealed class DummyRewardCatalog(byte raidType,StageResourceIdentity sourceId,LocalRaidMode mode=LocalRaidMode.Normal):ILocalRaidSourceRewardCatalog
    {
        private readonly LocalRaidRewardSource _source=new(raidType,sourceId,"reward-id",
            new("reset-id","ev",2,2,6,DayOfWeek.Saturday,true,false),
            [
                new(0,0,LocalRaidRewardCountScope.CurrentPhase,[],[],
                    [
                        new("pool-gold",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"party_card",-1,100,9001,[],"src1")]),
                        new("pool-mat",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"squad_item",-1,100,9002,[],"src2")])
                    ],"ev0"),
                new(1,0,LocalRaidRewardCountScope.Cumulative,[],[],
                    [new("pool-final",LocalRaidRewardAudience.EveryEligibleMember,[new(0,"party_card",-1,100,9001,[],"src3")])],"ev1")
            ],null){Mode=mode};
        public LocalRaidRewardSource Get(byte t)=>_source;
        public LocalRaidRewardSource Get(byte t,LocalRaidMode m)=>_source;
        public LocalGiftBoxDefinition GetBooster(uint template)
        {
            var itemTemplate=template==9001
                ?new LocalItemTemplate(490021380,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,ushort.MaxValue,new('E',64)){PvfGiftItem=true}
                :new LocalItemTemplate(490021193,LocalItemKind.Stackable,57,104,ushort.MaxValue,10000,0,1,ushort.MaxValue,new('F',64));
            uint count=template==9001?1u:50u;
            var boxTemplate=new LocalItemTemplate(template,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,ushort.MaxValue,new('9',64)){PvfGiftItem=true};
            return new(boxTemplate,-1,[])
            {
                RandomUse=true,
                RandomPools=[new(1,[new(100,new(itemTemplate.TemplateId,count,itemTemplate))])]
            };
        }
    }

    private sealed class Phase2DeliverySource(byte raidType,LocalRaidMode mode=LocalRaidMode.Normal):TimeProvider,ILocalRaidSharedRuntimeServices
    {
        public long Tick=10_000;
        public bool ClearPhase0OnClock,AdvanceToPhase2OnClock,ClearFinalPhaseOnClock;
        private readonly StageProgram _program=mode==LocalRaidMode.Guide
            ?MakeProgram(raidType) with {Mode=mode,ModeEntryCosts=[new(501,1)],Common=MakeProgram(raidType).Common with {RaidMemberMax=1,RaidPartyMax=1}}
            :MakeProgram(raidType);
        private readonly Dictionary<(byte,byte,uint),LocalRaidDungeonDefinition> _dungeons=[];
        public TimeProvider Time=>this;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Tick;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).AddMilliseconds(Tick-10_000);
        public StageProgram GetProgram(byte type)=>_program;
        public StageProgram GetProgram(byte type,LocalRaidMode m)=>_program;
        public LocalRaidDungeonDefinition GetDungeon(byte type,byte stage,uint dungeon)
        {
            if(_dungeons.TryGetValue((type,stage,dungeon),out var cached))return cached;
            var r0=new LocalDungeonRoom(0,0,100000862,[new(109011200,100,3){BlocksRoom=true}]);
            var layout=new LocalDungeonDefinition(dungeon,95,0,0,0,r0)
                {Rooms=[r0],ResourceHash=new('6',64),UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0};
            var created=new LocalRaidDungeonDefinition(type,stage,dungeon,new('7',64),layout,null);
            _dungeons[(type,stage,dungeon)]=created;
            return created;
        }
        public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram program,LocalRaidDungeonDefinition? dungeon)=>true;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)
            =>new(c.Program,c.Stage,c.Mechanics,c.EvidenceId,c.TimestampFrequency,c.Utc.ToUnixTimeSeconds());
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c)=>c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Clock=>[new StageClockFact()],
            LocalRaidSharedRuntimeEventKind.Enter=>[new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.SirocoTerminal=>[new StageClockFact()],
            _=>[]
        };
        public bool Consumes(StageRuntimeRequest request)=>true;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c,StageExecutionPlan p,LocalRaidMechanicsSnapshot m)
        {
            var stage=p.After;
            var runs=LocalRaidSharedSourceServices.Runs(c);
            var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();
            if(c.Kind==LocalRaidSharedRuntimeEventKind.Activation)
            {
                m=m with {SharedSource=new(p.Scope,0,c.Tick,c.Tick+1_800_000,c.Tick+3_600_000,null,null,
                    ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty){PreparationStarted=true}};
            }
            else if(c.Kind==LocalRaidSharedRuntimeEventKind.Clock)
            {
                if(ClearPhase0OnClock)
                {
                    ClearPhase0OnClock=false;
                    stage=stage with {Version=stage.Version+1,Cleared=true};
                    long breakDue=c.Tick+300_000;
                    m=m with {SharedSource=m.SharedSource! with {NextPhaseAtTick=breakDue}};
                    effects.Add(new LocalRaidSharedPhaseEffect(stage.Scope,c.EvidenceId,1,breakDue));
                }
                else if(AdvanceToPhase2OnClock)
                {
                    AdvanceToPhase2OnClock=false;
                    var scope1=stage.Scope with {StageIndex=1,PhaseGeneration=stage.Scope.PhaseGeneration+1};
                    var fresh=StageRuntimeKernel.Create(c.Program,scope1) with {ClockTick=c.Tick};
                    var source1=new LocalRaidSharedSourceSnapshot(scope1,0,c.Tick,c.Tick+2_400_000,null,null,null,
                        ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty);
                    var nextMech=new LocalRaidMechanicsSnapshot(scope1,m.Members){SharedSource=source1};
                    var stepPlan=new StageExecutionPlan(scope1,0,Guid.NewGuid(),"dep",fresh,[],[],1,false);
                    effects.Add(new LocalRaidSharedVmStepEffect(scope1,Guid.NewGuid(),stepPlan));
                    effects.Add(new LocalRaidSharedPhaseEffect(stage.Scope,c.EvidenceId,1,c.Tick));
                    return new(fresh,nextMech,ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
                }
                else if(ClearFinalPhaseOnClock)
                {
                    ClearFinalPhaseOnClock=false;
                    stage=stage with {Version=stage.Version+1,Cleared=true};
                    effects.Add(new LocalRaidSharedPhaseEffect(stage.Scope,c.EvidenceId,null,c.Tick));
                    effects.Add(new LocalRaidSharedEndedEffect(stage.Scope,c.EvidenceId,LocalRaidSharedEndReason.Completed));
                    return new(stage,m,ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,LocalRaidSharedRuntimePhase.Ended,effects.ToImmutable());
                }
            }
            return new(stage,m,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
        }
        public long? NextDue(LocalRaidSharedRuntime runtime)
            =>ClearPhase0OnClock||AdvanceToPhase2OnClock||ClearFinalPhaseOnClock?Tick:null;
    }
}
