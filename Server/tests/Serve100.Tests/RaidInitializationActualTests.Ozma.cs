using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RaidInitializationActualTests
{
    private static async Task ActualOzmaPhases()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var stream=File.OpenRead(config.PvfPath);
        string digest=Convert.ToHexString(SHA256.HashData(stream));
        var archive=new StageArchiveIdentity(digest,stream.Length);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,sourceSha256:digest,stableSource:true);
        var resources=new LocalRaidResourceCatalog(pvf);
        resources.Prepare();
        var stages=new LocalRaidStageCatalog(pvf,resources,archive);
        stages.Prepare();
        var layouts=new LocalRaidDungeonCatalog(pvf,resources,stages);
        layouts.Prepare();
        var products=new LocalRaidSharedSourceCatalog(pvf,stages.AllPrograms,archive,layouts);
        var services=new LocalRaidSharedSourceServices(stages,layouts,products.Forms,products.Gates,
            ozmaNative:products.OzmaNative,ozmaPersonal:products.OzmaPersonal);
        var lobbies=new LocalRaidLobbyCatalog(pvf,resources);
        lobbies.Prepare();

        await using var session=new GameSession(4,new ActualSharedSourceIdle());
        foreach(var mode in new[]{LocalRaidMode.Normal,LocalRaidMode.Guide})
        {
            bool guide=mode==LocalRaidMode.Guide;
            byte channel=guide?(byte)78:(byte)76;
            var member=new LocalPlayerIdentity(session,"ozma-phase-test",session.Id,1,23,1,channel,channel,1);
            var program=services.GetProgram(7,mode);
            Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Activation,program,null),$"{mode} activation rejected");
            Check.True(program.Common.PhaseTimeOverRaw.SequenceEqual(new[]{1800,1200}));
            Check.Equal<int?>(guide?3600:null,program.Common.PhaseTotalTimeOverRaw);
            const long start=100, frequency=10;
            var utc=new DateTimeOffset(2026,11,19,0,0,0,TimeSpan.Zero);
            var scope=new StageExecutionScope(session.Id,1,Guid.NewGuid(),7,0,1,StageRuntimeKernel.SourceIdentity(program));
            var initial=LocalRaidInitialization.Prepare(program,scope,[member.Uid],Guid.NewGuid(),start,utc,frequency,123);
            var lobby=lobbies.Get(7)!;
            var raid=new LocalSharedRaid(scope.RaidId,1,channel,channel,7,LocalRaidPhase.Running,[],7,lobby.SourceHash,1,member,
                [new(member,"PhaseTest",2,1,100,1,0,Guid.Empty,1)]){Mode=mode};
            var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),Guid.NewGuid(),raid,[],lobby,program,
                initial.Image,initial.Before,initial.Mechanics);
            var runtime=new LocalRaidSharedRuntime(scope.RaidId,1,1,LocalRaidSharedRuntimePhase.Running,reservation,initial.Before,
                initial.Mechanics,new(frequency,start,utc,123),null,ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,[],[],1);

            LocalRaidSharedPlanningContext Context(LocalRaidSharedRuntimeEventKind kind,long tick,LocalRaidSharedRun? run=null)
                =>new(kind,program,runtime.Stage,runtime.Mechanics,runtime,null,run,member,null,Guid.NewGuid(),tick,
                    utc.AddSeconds((double)(tick-start)/frequency),frequency);

            LocalRaidSharedSourceMaterialization Apply(LocalRaidSharedPlanningContext context,StageOwnerFact? fact=null)
            {
                var planner=services.CreatePlanner(context);
                var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,frequency),
                    [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
                var stage=context.Stage;
                var plan=new StageRuntimeKernel().Plan(program,stage,new(stage.Scope,stage.Version,context.Tick,context.EvidenceId,
                    fact??initial.Activation(planner)),dependencies);
                Check.True(plan.OrderedRequests.All(services.Consumes));
                var result=services.MaterializeExternal(context,plan,planner.Materialize(plan,dependencies));
                runtime=runtime with {Version=runtime.Version+1,Stage=result.Stage,Mechanics=result.Mechanics,Runs=result.Runs,Phase=result.Phase};
                return result;
            }

            LocalRaidSharedSourceMaterialization Clock(long tick)
                =>Apply(Context(LocalRaidSharedRuntimeEventKind.Clock,tick),new StageClockFact());

            Apply(Context(LocalRaidSharedRuntimeEventKind.Activation,start) with {EvidenceId=initial.Image.EvidenceId});
            var first=runtime.Mechanics.SharedSource!;
            Check.Equal(scope,runtime.Stage.Scope);
            Check.True(!runtime.Stage.Cleared&&runtime.Stage.Dungeons.ContainsValue(StageDungeonState.Open));
            Check.Equal(start+1800*frequency,first.PhaseDeadlineTick);
            Check.Equal<long?>(guide?start+3600*frequency:null,first.TotalDeadlineTick);
            long opening=first.StartAtTick??start;
            if(first.StartAtTick.HasValue)Clock(opening);
            Check.True(runtime.Mechanics.SharedSource!.PreparationStarted);

            // The owner supplies completed boss rooms, while the actual PVF controls which dungeon opens next.
            uint guideBranch=runtime.Stage.Dungeons.GetValueOrDefault(new(400001553))==StageDungeonState.Open?400001553u:400001551u;
            uint[] route=guide?[guideBranch,400001552]:[100000594,100000596,100000604,100000603,100000599,100000601];
            if(guide)Check.Equal(StageDungeonState.Hidden,runtime.Stage.Dungeons[new(guideBranch==400001553?400001551:400001553)]);
            long clearedAt=opening;
            Guid partyId=Guid.NewGuid();
            LocalRaidSharedRun Enter(uint dungeonId,long tick)
            {
                Check.Equal(StageDungeonState.Open,runtime.Stage.Dungeons[new((int)dungeonId)]);
                var dungeon=services.GetDungeon(7,mode,runtime.Stage.Scope.StageIndex,dungeonId);
                Check.True(services.Supports(LocalRaidSharedRuntimeEventKind.Enter,program,dungeon));
                var entered=new LocalRaidSharedRun(partyId,1,1,member,Guid.NewGuid(),dungeon,123,402,403,LocalDungeonPhase.Ready,
                    dungeon.Layout.Start,1,true,false,[new(member,0,LocalRaidSharedMemberLife.Ready)],[],[]);
                var enter=Context(LocalRaidSharedRuntimeEventKind.Enter,tick,entered);
                foreach(var fact in services.Facts(enter))
                    Apply(Context(LocalRaidSharedRuntimeEventKind.Enter,tick,entered),fact);
                return entered;
            }
            foreach(uint dungeonId in route)
            {
                var entered=Enter(dungeonId,clearedAt);
                var layout=entered.Prepared.Layout;
                var boss=LocalDungeonNavigation.OrderedRooms(layout).Single(room=>room.X==layout.BossX&&room.Y==layout.BossY);
                clearedAt+=frequency;
                var run=entered with {Room=boss,RoomGeneration=2,Cleared=true,ClearedAtTick=clearedAt};
                var clear=Context(LocalRaidSharedRuntimeEventKind.Clear,clearedAt,run);
                foreach(var fact in services.Facts(clear))
                {
                    Apply(Context(LocalRaidSharedRuntimeEventKind.Clear,clearedAt,run),fact);
                    if(runtime.Stage.Cleared)break;
                }
                Check.Equal(StageDungeonState.Cleared,runtime.Stage.Dungeons[new((int)dungeonId)]);
                if (dungeonId == 100000604)
                {
                    Check.Equal((100002883u, (byte)4, (byte)0), (run.Room.MapId, run.Room.X, run.Room.Y));
                    Check.True(LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(program, run, 100000602));
                    Check.True(!LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(program, run, 100000597));
                    Check.True(!LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(program, run, null));
                    byte[] directMoveNotice = Client110DungeonPackets.DirectMoveN27(Client110DungeonPackets.DirectMoveEnableMask);
                    Check.Equal(44, directMoveNotice.Length);
                    Check.Bytes(new byte[] { 1, 1 }, directMoveNotice[..2]);
                    var precedingRoom = layout.Rooms.Single(room => room.X == 3 && room.Y == 0);
                    Check.True(!LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(program, run with { Room = precedingRoom }, 100000602));
                }
            }
            Check.True(runtime.Stage.Cleared,$"{mode} terminal {route[^1]} did not clear phase one");
            Check.Equal(1,runtime.Stage.Symbols[program.Symbols["1PHASE SUCCESS"].Key]);
            long next=clearedAt+(guide?10:300)*frequency;
            Check.Equal(next,runtime.Mechanics.SharedSource!.NextPhaseAtTick!.Value);
            Clock(next-1);
            Check.Equal(scope,runtime.Stage.Scope);
            var transition=Clock(next);
            var second=runtime.Mechanics.SharedSource!;
            Check.Equal(LocalRaidSharedRuntimePhase.Running,transition.Phase);
            Check.Equal(scope with {StageIndex=1,PhaseGeneration=2},runtime.Stage.Scope);
            Check.True(transition.Effects.OfType<LocalRaidSharedPhaseEffect>().Any(change=>change.NextStage==1&&change.AtTick==next));
            Check.Equal(1,runtime.Stage.Symbols[program.Symbols["2PHASE INIT"].Key]);
            Check.True(!runtime.Stage.Cleared&&second.OzmaDomain?.Scope==runtime.Stage.Scope);
            Check.Equal(next,second.PhaseStartedAtTick);
            Check.Equal(next+1200*frequency,second.PhaseDeadlineTick);
            Check.Equal(first.TotalDeadlineTick,second.TotalDeadlineTick);
            uint phaseTwoEntry=(uint)runtime.Stage.Dungeons.Where(row=>row.Value==StageDungeonState.Open).Min(row=>row.Key.Value);
            var throne=Enter(phaseTwoEntry,next);
            var throneRoom=throne.Prepared.Layout.Rooms.Single(room=>room.MapId==(guide?400004368u:100002924u));
            var arrived=throne with {Room=throneRoom,RoomGeneration=2};
            var move=Context(LocalRaidSharedRuntimeEventKind.MapEntered,next+1,arrived) with {BeforeRun=throne};
            var sanity=move.Mechanics.Sanity!;
            int minimum=OzmaSanityDefinition.Freeze(program).Fields["THRONE OF THE CHAOS ENTER LIMIT"][0];
            var atLimit=sanity.Members[member.Uid] with {Current=minimum};
            move=move with {Mechanics=move.Mechanics with {Sanity=sanity with {Members=sanity.Members.SetItem(member.Uid,atLimit)}}};
            var closed=move with {Stage=move.Stage with {Symbols=move.Stage.Symbols.SetItem(216,0)}};
            if(guide)
            {
                Check.True(move.Stage.Symbols.GetValueOrDefault(216)==0);
                var hidden=move with {Stage=move.Stage with {Dungeons=move.Stage.Dungeons.SetItem(new((int)phaseTwoEntry),StageDungeonState.Hidden)}};
                Check.Throws<InvalidDataException>(()=>services.Facts(hidden));
                var finalRoom=throne.Prepared.Layout.Rooms.Single(room=>room.MapId==400004370);
                Check.True(services.Facts(move with {ProposedRun=arrived with {Room=finalRoom}}).OfType<StageOwnerMapEntered>().Any());

                void Damage(LocalRaidSharedRun encounter,uint cumulative)
                {
                    var damage=Context(LocalRaidSharedRuntimeEventKind.SourceSymbol,next+2,encounter) with {BeforeRun=encounter};
                    damage=damage with {SourceSymbol=new(LocalRaidSharedSourceServices.Fence(damage,encounter),234,cumulative,0,1)};
                    Apply(damage,services.Facts(damage).Single());
                }
                foreach(var fact in services.Facts(move))Apply(move,fact);
                Damage(arrived,8000);
                Check.Equal(2000,runtime.Stage.Symbols[302]);
                Damage(arrived,10000);
                Check.Equal(1,runtime.Stage.Symbols[302]);
                Check.Equal(9999,runtime.Stage.Symbols[234]);

                var final=arrived with {Room=finalRoom,RoomGeneration=4};
                var finalMove=Context(LocalRaidSharedRuntimeEventKind.MapEntered,next+2,final) with {BeforeRun=arrived};
                foreach(var fact in services.Facts(finalMove))Apply(finalMove,fact);
                Check.Equal(1,runtime.Stage.Symbols[240]);
                var boss=LocalRaidOzmaModeRules.CurrentActors(final).Single(row=>row.Monster is {Type:3,Dummy:false}).Actor;
                var corpse=final with {DeadActors=final.DeadActors.Add(boss),Cleared=true};
                var body=new byte[74];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body,boss);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),member.Uid);
                LocalRaidSharedPlanningContext FinalDeath()=>Context(LocalRaidSharedRuntimeEventKind.MonsterDeath,next+2,corpse)
                    with {BeforeRun=final,Monster=boss,NativeDeathReport=new(member.Uid,[..body])};
                Check.Throws<InvalidDataException>(()=>services.Facts(FinalDeath()));
                Damage(final,10000);
                Check.Equal(0,runtime.Stage.Symbols[302]);
                var defeated=FinalDeath();
                Check.Throws<InvalidDataException>(()=>services.Facts(defeated with {NativeDeathReport=null}));
                Check.Throws<InvalidDataException>(()=>services.Facts(defeated with {Stage=defeated.Stage with {Symbols=defeated.Stage.Symbols.SetItem(240,0)}}));
                Check.True(services.Facts(defeated).Single() is StageOwnerBossKilled {Monster:109010898});
            }
            else Check.Throws<InvalidDataException>(()=>services.Facts(closed));
            var permitted=guide?move:move with {Stage=move.Stage with {Symbols=move.Stage.Symbols.SetItem(216,1)}};
            Check.True(services.Facts(permitted).OfType<StageOwnerMapEntered>().Any());
            var low=permitted with {Mechanics=permitted.Mechanics with {Sanity=sanity with
                {Members=sanity.Members.SetItem(member.Uid,atLimit with {Current=minimum-1})}}};
            Check.Throws<InvalidDataException>(()=>services.Facts(low));
            Console.WriteLine($"Actual Ozma {mode}: phase0 route={string.Join(',',route)}, phase1 entry={phaseTwoEntry}, "
                +$"phase durations={(first.PhaseDeadlineTick-start)/frequency},{(second.PhaseDeadlineTick-next)/frequency} seconds, "
                +$"total duration={(second.TotalDeadlineTick-start)/frequency} seconds");
        }
    }
}
