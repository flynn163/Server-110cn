using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalRaidSharedSourceServices
{
    public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext context)
    {
        try{return SourceFacts(context);}
        catch(Exception error)when(SourceFault(error)){throw new InvalidDataException("Shared source rejected the exact current fact",error);}
    }
    private ImmutableArray<StageOwnerFact> SourceFacts(LocalRaidSharedPlanningContext context)
    {
        var run=context.ProposedRun??context.BeforeRun;
        switch(context.Kind)
        {
            case LocalRaidSharedRuntimeEventKind.SirocoTerminal:return SirocoTerminalFacts(context);
            case LocalRaidSharedRuntimeEventKind.Clock:
            case LocalRaidSharedRuntimeEventKind.PhaseBreakSkipped:return [new StageClockFact()];
            case LocalRaidSharedRuntimeEventKind.Revival:return [new StageClockFact()];
            case LocalRaidSharedRuntimeEventKind.Enter:
                if(run is null||!run.Entered||!run.Occupies)throw Bad("Enter needs the proposed actual registered party run");
                if(context.Mechanics.SharedSource is {PreparationStarted:false,StartAtTick:not null})throw Bad("The actual source start delay has not completed");
                CheckMap(context,run,entering:true);
                if(context.Stage.Scope.RaidType==2&&!context.Stage.Dungeons.ContainsKey(new(checked((int)run.Prepared.Dungeon))))
                    return [new StageOwnerMapEntered(new(checked((int)run.Room.MapId)))];
                return [new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered,new(checked((int)run.Prepared.Dungeon))),new StageOwnerMapEntered(new(checked((int)run.Room.MapId)))];
            case LocalRaidSharedRuntimeEventKind.MapEntered:
                if(run is null||!run.Occupies)throw Bad("Map entry needs its current real run");CheckMap(context,run,entering:false);
                return [new StageOwnerMapEntered(new(checked((int)run.Room.MapId)))];
            case LocalRaidSharedRuntimeEventKind.MonsterDeath:
                CheckTerminalReport(context);
                var kills=BossKilledFacts(context);
                if(context.Stage.Scope is {RaidType:7,StageIndex:0}&&run is {Prepared.Dungeon:100000601,Cleared:true}
                    &&context.Stage.Symbols.GetValueOrDefault(209)!=1)
                {
                    // Some 110 clients send the actual boss C39 without a final
                    // C654(208,0). Feed HP first. The source still owns 209.
                    if(!CanReportKhazanZero(context))throw Bad("No authorized Khazan death in the active altar window");
                    return [new StageOwnerSymbolValue(Symbol(context.Program,208),0),..kills];
                }
                return kills;
            case LocalRaidSharedRuntimeEventKind.Clear:
                if(run is null||!run.Cleared)throw Bad("Clear needs the accepted actual generated actor terminal");
                if(context.Stage.Scope is {RaidType:7,StageIndex:0}&&run.Prepared.Dungeon==100000601
                    &&(context.Stage.Symbols.GetValueOrDefault(207,1)!=0||context.Stage.Symbols.GetValueOrDefault(209)!=1))
                    throw Bad("Khazan clear needs source death authorization");
                if(context.Stage.Scope.RaidType==2&&!context.Stage.Dungeons.ContainsKey(new(checked((int)run.Prepared.Dungeon))))
                {
                    var fwClearArea=context.Mechanics.FiendwarDomain is {} fwDomClear
                        ?FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDomClear,run)
                        :FiendwarDomainPlanner.FindAreaByDungeon(context.Program,run.Prepared.Dungeon);
                    return fwClearArea is null?[]:[new StageOwnerAreaClearedFact(fwClearArea.Index)];
                }
                var source=Declaration(context.Program,context.Stage.Scope.StageIndex,run.Prepared.Dungeon);
                if(context.Stage.Scope.RaidType is 0 or 1&&source.HpBinding is {} decrementedHp)
                {
                    int currentHp=context.Stage.Symbols.GetValueOrDefault(decrementedHp.Symbol.Key,decrementedHp.InitialValueRaw);
                    int nextHp=currentHp>1?currentHp-1:0;
                    if(nextHp>0)return [new StageOwnerSymbolValue(decrementedHp.Symbol,nextHp)];
                    return [new StageOwnerSymbolValue(decrementedHp.Symbol,0),new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),
                        new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
                }
                if(context.Stage.Scope.RaidType==6&&source.HpBinding is {} sirocoHp&&sirocoHp.InitialValueRaw>1)
                {
                    int remaining=context.Stage.Symbols.GetValueOrDefault(sirocoHp.Symbol.Key,sirocoHp.InitialValueRaw);
                    if(remaining>1)
                        return [new StageOwnerSymbolValue(sirocoHp.Symbol,remaining-1),
                            new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
                }
                if(context.Stage.Scope.RaidType==7&&source.HpBinding is {} ozmaHp)
                    return [new StageOwnerSymbolValue(ozmaHp.Symbol,ozmaHp.InitialValueRaw),new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),
                        new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
                if(source.HpBinding is {} clearHp)
                    return [new StageOwnerSymbolValue(clearHp.Symbol,0),new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),
                        new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
                return [new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),
                    new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
            case LocalRaidSharedRuntimeEventKind.FiendwarMoveArea:
                return context.FiendwarChangedAreas.IsDefaultOrEmpty
                    ?[]:[..context.FiendwarChangedAreas.Select(area=>new StageOwnerAreaEventFact(StageAreaEventKind.StateChanged,area))];
            case LocalRaidSharedRuntimeEventKind.Return:
            case LocalRaidSharedRuntimeEventKind.Retire:
                if(context.BeforeRun is not {Entered:true} old||old.Cleared||run is {AreaTransition:true})return [];
                // A partial member retirement does not manufacture a whole-party GIVEUP.
                if(run is not null&&run.Members.Any(member=>member.Life!=LocalRaidSharedMemberLife.Exited))return [];
                if(context.Stage.Scope.RaidType==2&&!context.Stage.Dungeons.ContainsKey(new(checked((int)old.Prepared.Dungeon))))
                {
                    var fwArea=context.Mechanics.FiendwarDomain is {} fwDom
                        ?FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDom,old)
                        :FiendwarDomainPlanner.FindAreaByDungeon(context.Program,old.Prepared.Dungeon);
                    return fwArea is null?[]:[new StageOwnerAreaEventFact(StageAreaEventKind.GaveUp,fwArea.Index)];
                }
                return [new StageOwnerDungeonOccurrence(StageDungeonEventKind.GaveUp,new(checked((int)old.Prepared.Dungeon)))];
            case LocalRaidSharedRuntimeEventKind.SourceSymbol:return SourceSymbolFacts(context);
            default:return [];
        }
    }
    private static ImmutableArray<StageOwnerFact> BossKilledFacts(LocalRaidSharedPlanningContext context)
    {
        if(!context.Program.Stages.Single(stage=>stage.WireIndex==context.Stage.Scope.StageIndex).Rules.Any(rule=>rule.EventFilter is StageBossKilledEvent))return [];
        var before=context.BeforeRun??throw Bad("Boss death needs its original run");
        if(context.Stage.Scope.RaidType==1&&before.Prepared.Layout.RaidClearCondition is {DestroyObject:true}&&before.Room.Monsters.Length==0)return [];
        var after=context.ProposedRun??throw Bad("Boss death needs its proposed death fact");
        if(context.Monster is not {} actor||before.RunId!=after.RunId||before.RoomGeneration!=after.RoomGeneration
            ||before.Room!=after.Room||before.DeadActors.Contains(actor)||!after.DeadActors.Contains(actor))
            throw Bad("Boss death must add this actual generated actor once in its current room");
        int offset=0;foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(before.Prepared.Layout)))
        {if(room==before.Room)break;offset=checked(offset+room.Monsters.Length+room.Companions.Length);}
        int index=actor-before.ActorFirst-offset;
        if(index<0||index>=before.Room.Monsters.Length)throw Bad("Boss death actor is outside the actual room");
        var monster=before.Room.Monsters[index];
        if(monster.Type!=3||monster.Dummy&&!LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(context.Program,before,actor,context.NativeDeathReport))return [];
        // A stage without this event retains its original ordinary VM behavior.
        return context.Program.Stages.Single(stage=>stage.WireIndex==context.Stage.Scope.StageIndex).Rules
            .Any(rule=>rule.EventFilter is StageBossKilledEvent killed&&killed.Monster==monster.Code)
            ?[new StageOwnerBossKilled(monster.Code)]:[];
    }
    private static StageDungeonDefinition Declaration(StageProgram program,byte phase,uint dungeon)
        =>program.Stages.Single(stage=>stage.WireIndex==phase).Dungeons.SingleOrDefault(row=>(uint)row.Id.Value==dungeon)
            ??throw Bad("Run dungeon has no actual current-phase declaration");
    private static (ushort Actor,LocalDungeonMonster Monster) Boss(LocalRaidSharedRun run)
    {
        if(LocalRaidOzmaModeRules.TrySourceBoss(run) is {} sourceBoss)return sourceBoss;
        int offset=0;
        foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {
            if(room==run.Room)
            {
                var matches=room.Monsters.Select((monster,index)=>(Monster:monster,Actor:checked((ushort)(run.ActorFirst+offset+index))))
                    .Where(row=>row.Monster.Type==3&&!row.Monster.Dummy&&!run.DeadActors.Contains(row.Actor)).ToArray();
                if(matches.Length!=1)throw Bad("Source report needs exactly one actual living generated Type3 boss in the current scene");
                return(matches[0].Actor,matches[0].Monster);
            }
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        throw Bad("Actual current scene is not in its prepared actor layout");
    }
    internal static (ushort Actor,LocalDungeonMonster Monster) SharedBoss(LocalRaidSharedRun run)=>Boss(run);
    // The source template is called Dummy. Its actual map row is [boss], without a [dummy] marker.
    internal static (ushort Actor,LocalDungeonMonster Monster) SharedSirocoController(LocalRaidSharedRun run)
    {
        uint map=LocalRaidSirocoModeSource.BossMap(run.Prepared.Mode,run.Prepared.Dungeon);
        uint code=LocalRaidSirocoModeSource.Controller(run.Prepared.Mode);
        if(!run.Entered||run.Phase!=LocalDungeonPhase.Ready||run.Room.MapId!=map)throw Bad("Native controller left its actual loaded source boss scene");
        int offset=0;
        foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {
            if(room==run.Room)
            {
                var rows=room.Monsters.Select((monster,index)=>(Monster:monster,Actor:checked((ushort)(run.ActorFirst+offset+index))))
                    .Where(row=>row.Monster.Code==code&&!run.DeadActors.Contains(row.Actor)).ToArray();
                if(rows.Length!=1)throw Bad("Source report requires one actual living prepared mode controller");return(rows[0].Actor,rows[0].Monster);
            }
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        throw Bad("Actual Siroco controller is absent from its current prepared scene");
    }
    private static void Reporter(LocalRaidSharedPlanningContext context,LocalRaidSharedRun run)
    {
        if(context.Mechanics.SharedSource is {} clock&&(context.Tick>=clock.PhaseDeadlineTick
            ||clock.TotalDeadlineTick is {} total&&context.Tick>=total))throw Bad("Source report arrived after its actual phase/total deadline");
        if(context.Stage.Scope is {RaidType:6,StageIndex:1}&&LocalRaidSirocoModeSource.IsFinal(context.Program.Mode,run.Prepared.Dungeon)
            &&context.Stage.Timers.TryGetValue(new(StageTimerFamily.Ordinary,13,99999),out var bossWindow)
            &&context.Tick>=bossWindow.DueTick)throw Bad("Source Siroco boss window has already expired");
        if(context.Member is not {} reporter||!run.Entered||run.Phase!=LocalDungeonPhase.Ready||run.Cleared
            ||!run.Members.Any(member=>member.Identity==reporter&&member.Life==LocalRaidSharedMemberLife.Ready)
            ||context.Runtime is null||context.Runtime.RetiredBindings.Contains(reporter))throw Bad("Source report requires an actual Ready real member in its active run");
    }
    private ImmutableArray<StageOwnerFact> SourceSymbolFacts(LocalRaidSharedPlanningContext context)
    {
        var input=context.SourceSymbol??throw Bad("No closed native source-symbol input");
        var run=context.BeforeRun??throw Bad("No exact source run");Reporter(context,run);
        if(context.Stage.Scope.RaidType is not (0 or 1 or 2)&&input.Mode!=0)throw Bad("Only exact native mode0 source reports are supported");
        if(context.Stage.Scope.RaidType==2)
        {
            if(FiendwarDomainPlanner.TryResolveSourceSymbol(context.Program,context.Stage,run,input.Key,input.Value,input.Mode,out int? fwKey,out int fwVal))
                return fwKey is {} fk?[new StageOwnerSymbolValue(Symbol(context.Program,fk),fwVal)]:[];
            throw Bad("No Fiendwar source consumer accepts this client symbol report");
        }
        if(context.Stage.Scope.RaidType==0)
        {
            if(AntonDomainPlanner.TryResolveSourceSymbol(context.Program,context.Stage,run,input.Key,input.Value,input.Mode,
                out int? newKey,out int newValue,out var nativeBonus))
            {
                if(newKey is {} symKey)return [new StageOwnerSymbolValue(Symbol(context.Program,symKey),newValue)];
                if(nativeBonus is not null)return [new StageClockFact()];
            }
            throw Bad("No Anton source consumer accepts this client symbol report");
        }
        if(context.Stage.Scope.RaidType==1)
        {
            if(LukeDomainPlanner.TryResolveSourceSymbol(context.Program,context.Stage,run,input.Key,input.Value,input.Mode,
                out int? newKey,out int newValue,out var nativeBonus))
            {
                if(newKey is {} symKey)return [new StageOwnerSymbolValue(Symbol(context.Program,symKey),newValue)];
                if(nativeBonus is not null)return [new StageClockFact()];
            }
            throw Bad("No Luke source consumer accepts this client symbol report");
        }
        if(context.Stage.Scope is {RaidType:6,StageIndex:1}&&input.Key is >=227 and <=229)
        {
            _=SharedSirocoController(run);
            return [CreatePlanner(context).SharedDelegatedFact??throw Bad("Missing exact source-qualified Siroco native controller stream fact")];
        }
        var boss=Boss(run);
        if(context.Stage.Scope is {RaidType:6,StageIndex:0})
        {
            var gateBindings=gates(context.Program);
            var binding=gateBindings?.Bindings.SingleOrDefault(value=>(uint)value.Dungeon.Value==run.Prepared.Dungeon)
                ??throw Bad("Only an actual prepared ordinary gate run may report a threshold");
            if(run.Prepared.SourceHash!=binding.Prepared.SourceHash||run.Prepared.Layout.ResourceHash!=binding.Prepared.Layout.ResourceHash
                ||run.Room.MapId!=(uint)binding.Map.Value||boss.Monster.Code!=binding.MonsterCode
                ||input.Key!=(uint)binding.Kill.Key||input.Value!=1)throw Bad("Gate report differs from this actual boss/source and its own threshold key/value1");
            // ClientDelegated gate threshold is not HP validation, actor death, spawn, revival or a terminal.
            var gateFacts=ImmutableArray.CreateBuilder<StageOwnerFact>(4);
            gateFacts.Add(new StageOwnerSymbolValue(binding.Kill,1));
            if(context.Runtime is {} runtime&&!runtime.CombatParties.IsDefaultOrEmpty)
            {
                int activeParties=runtime.CombatParties.Count(p=>p.Members.Any(m=>!runtime.RetiredBindings.Contains(m.Identity)));
                int required=activeParties>=4?4:Math.Max(1,activeParties);
                if(required<4)
                {
                    var unlit=gateBindings!.Bindings.Where(other=>other.Kill.Key!=binding.Kill.Key
                        &&context.Stage.Symbols.GetValueOrDefault(other.Kill.Key)!=1).ToArray();
                    int litAfter=4-unlit.Length;
                    if(litAfter>=required&&unlit.Length>0)
                        foreach(var other in unlit)gateFacts.Add(new StageOwnerSymbolValue(other.Kill,1));
                }
            }
            return gateFacts.ToImmutable();
        }
        if(context.Stage.Scope is {RaidType:3,StageIndex:1}&&run.Prepared.Dungeon==LocalRaidModeRules.PreyBoss(context.Program.Mode)&&run.Room.MapId==LocalRaidModeRules.PreyBossMap(context.Program.Mode))
        {
            // Native C654 reports the boss arrival once the Isys room is loaded.
            if(input is {Key:216,Value:1}&&context.Program.Symbols.TryGetValue("ISYS INCOMING",out var incoming)&&incoming.Key==216)
                return [new StageOwnerSymbolValue(incoming,1)];
            if(input.Key==212&&input.Value<=10000&&input.Value<=context.Stage.Symbols.GetValueOrDefault(212,10000)
                ||input.Key==214&&input.Value<=1||input.Key==215&&input.Value<=1)
                return [new StageOwnerSymbolValue(Symbol(context.Program,checked((int)input.Key)),checked((int)input.Value))];
            throw Bad("Isys reports require their exact current native HP, update, pattern or arrival field");
        }
        if(context.Stage.Scope is {RaidType:7,StageIndex:0}&&run.Prepared.Dungeon==100000601&&run.Room.MapId==100002157
            &&input.Key==208&&input.Value<=100&&input.Value<=context.Stage.Symbols.GetValueOrDefault(208,100))
            return [new StageOwnerSymbolValue(Symbol(context.Program,208),checked((int)input.Value))];
        if(context.Stage.Scope is {RaidType:7,StageIndex:1}&&OzmaBossRun(run))
        {
            if(boss.Monster.Code!=109010898)throw Bad("Ozma source reports require the actual source-bound generated native boss actor");
            if(context.Program.Mode==LocalRaidMode.Guide&&input.Key is >=260 and <=264)
                return [ozmaNative?.Invoke(context.Program)?.TryGuideWindowFact(context.Program,context.Stage,run,input.Key,input.Value)
                    ??throw Bad("No exact source-bound Guide window accepts this native C654 report")];
            if(input.Key==257)
            {
                var reporter=run.Members.Single(member=>member.Identity==context.Member);
                if(input.Value!=1
                    ||context.Stage.Symbols.GetValueOrDefault(255)!=1
                    ||context.Stage.Symbols.GetValueOrDefault(256)<=0
                    ||reporter.PersonalScene is not {Active:true,Kind:LocalRaidSharedPersonalSceneKind.Counter} counterScene
                    ||context.Tick>=counterScene.DeadlineTick)
                    throw Bad("Ozma counter success requires an active Counter pattern, positive remaining count, and live Counter personal scene");
                var counterSuccess=Symbol(context.Program,257);
                return [new StageOwnerSymbolValue(counterSuccess,1),new StageOwnerSymbolValue(counterSuccess,0)];
            }
            uint ownEnd=checked((uint)(249+run.GroupNumber));
            int selected=context.Stage.Symbols.GetValueOrDefault(249);
            if(input.Key==ownEnd&&input.Value==1&&run.GroupNumber is >=1 and <=3&&selected is >=1 and <=3
                &&selected!=run.GroupNumber&&context.Stage.Symbols.GetValueOrDefault(300)==249)
                return [new StageOwnerSymbolValue(Symbol(context.Program,(int)ownEnd),1)];
            if(run.GroupNumber is <1 or >3)throw Bad("Ozma damage stream requires its actual native roster group1..3");
            uint key=checked((uint)(233+run.GroupNumber));
            if(input.Key!=key||input.Value>10000||input.Value<(uint)Math.Max(0,context.Stage.Symbols.GetValueOrDefault((int)key)))
                throw Bad("Ozma damage stream must be this actual native roster group's bounded cumulative source counter");
            int damage=(int)input.Value;
            if(run.Prepared.Mode==LocalRaidMode.Guide&&run.Room.MapId==400004368&&boss.Monster.Dummy)
            {
                // The first throne shares its damage with the final hunt target. Carry it forward,
                // reserving only the lethal unit for the room that actually spawns that target.
                if(!context.Stage.Symbols.TryGetValue(303,out int maximum)||maximum<=0)
                    throw Bad("The Guide throne has no positive source maximum HP");
                damage=Math.Min(damage,maximum-1);
            }
            return [new StageOwnerSymbolValue(Symbol(context.Program,(int)key),damage)];
        }
        throw Bad("No source-bound consumer accepts this client symbol report");
    }
    internal static bool KhazanWindow(StageExecutionState stage,long tick)
        =>stage.Scope is {RaidType:7,StageIndex:0}&&stage.Symbols.GetValueOrDefault(207,1)==0
            &&stage.Dungeons.GetValueOrDefault(new(100000598))==StageDungeonState.Closed
            &&stage.Timers.TryGetValue(new(StageTimerFamily.Ordinary,3,100000598),out var timer)
            &&tick>=stage.ClockTick&&tick<timer.DueTick;
    internal static bool CanReportKhazanZero(LocalRaidSharedPlanningContext context)
    {
        if(context.Program.Mode!=LocalRaidMode.Normal||!KhazanWindow(context.Stage,context.Tick)
            ||context.BeforeRun is not {Prepared.Dungeon:100000601,Room.MapId:100002157} before
            ||context.ProposedRun is not {Cleared:true} after||before.RunId!=after.RunId||before.RoomGeneration!=after.RoomGeneration
            ||context.Monster is not {} actor||before.DeadActors.Contains(actor)||!after.DeadActors.Contains(actor)
            ||context.NativeDeathReport is not {} report||Boss(before).Actor!=actor)return false;
        var body=report.CompleteBody;
        return !body.IsDefault&&body.Length>=74&&body.Length==74+14*body[30]
            &&System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan())==actor
            &&System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan().Slice(4))==report.Owner;
    }
    private void CheckTerminalReport(LocalRaidSharedPlanningContext context)
    {
        var run=context.BeforeRun??throw Bad("Terminal report needs the exact still-alive before run");Reporter(context,run);
        if(run.Prepared.Layout.RaidClearCondition is {DestroyObject:true} cond
            &&run.Room.Monsters.Length==0&&run.Room.PassiveObjectCodes.Contains(cond.Code))
            return;
        if(context.Monster is not {} target)throw Bad("No actual generated target key");
        int offset=0;foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {if(room==run.Room)break;offset=checked(offset+room.Monsters.Length+room.Companions.Length);}
        int ordinal=target-run.ActorFirst-offset;
        if(ordinal<0||ordinal>=run.Room.Monsters.Length||run.Room.Monsters[ordinal].Type!=3)return;
        if(run.Room.Monsters[ordinal].Dummy&&(LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(context.Program,run,target,context.NativeDeathReport)
            ||LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(context.Program,run,target,context.NativeDeathReport)))return;
        if(context.Stage.Scope.RaidType is 0 or 1 or 2)
        {
            var bosses=run.Room.Monsters.Select((monster,index)=>(Monster:monster,Actor:checked((ushort)(run.ActorFirst+offset+index))))
                .Where(row=>row.Monster.Type==3&&!row.Monster.Dummy&&!run.DeadActors.Contains(row.Actor)).ToArray();
            if(bosses.Length==0||!bosses.Any(row=>row.Actor==target))
                throw Bad("Source report target is not a living non-dummy Type3 boss in the current scene");
            return;
        }
        var boss=Boss(run);if(target!=boss.Actor)return;
        if(context.Stage.Scope is {RaidType:6,StageIndex:0}&&gates(context.Program)?.Bindings.Any(value=>(uint)value.Dungeon.Value==run.Prepared.Dungeon)==true)
        {
            var bindings=gates(context.Program)!;
            if(bindings.Bindings.Any(value=>context.Stage.Symbols.GetValueOrDefault(value.Kill.Key)!=1))
                throw Bad("Final gate DESTROY is separate and requires all four current thresholds");
        }
        if(context.Stage.Scope is {RaidType:3,StageIndex:1}&&run.Prepared.Dungeon==LocalRaidModeRules.PreyBoss(context.Program.Mode)&&context.Stage.Symbols.GetValueOrDefault(212,10000)!=0)
            throw Bad("Final Isys terminal cannot bypass its current source HP-in-dungeon progress");
        if(context.Stage.Scope is {RaidType:7,StageIndex:0}&&run.Prepared.Dungeon==100000601
            &&(context.Stage.Symbols.GetValueOrDefault(207,1)!=0
                ||context.Stage.Symbols.GetValueOrDefault(209)!=1&&!CanReportKhazanZero(context)))
            throw Bad("Khazan terminal is still prohibited by the actual source deathless/death authorization");
        if(context.Stage.Scope is {RaidType:6,StageIndex:1}&&context.Program.Special.SharedHp.Any(binding=>(uint)binding.Dungeon.Value==run.Prepared.Dungeon)
            &&context.Stage.Symbols.GetValueOrDefault(226,10000)>0)throw Bad("Siroco final DESTROY cannot bypass current source aggregate progress");
        if(context.Stage.Scope is {RaidType:7,StageIndex:1}&&OzmaBossRun(run))
        {
            if(context.Stage.Symbols.GetValueOrDefault(302,10000)>0||context.Stage.Symbols.GetValueOrDefault(242)!=0)
                throw Bad("Ozma final DESTROY cannot bypass actual pattern HP or source deathless gate");
            if(run.Prepared.Mode==LocalRaidMode.Guide&&(context.Stage.Symbols.GetValueOrDefault(240)!=1
                ||context.NativeDeathReport is null||!LocalRaidRecruiting.DeathClearsBossRoom(run,boss.Monster)))
                throw Bad("The Guide hunt requires the final form and its actual boss death report");
        }
    }
    private static StageSymbol Symbol(StageProgram program,int key)=>program.Symbols.Values.SingleOrDefault(symbol=>symbol.Key==key) is var result
        &&!string.IsNullOrEmpty(result.Name)?result:throw Bad("Missing exact canonical source symbol");
    internal static bool OzmaBossRun(LocalRaidSharedRun run)=>LocalRaidOzmaModeRules.IsBossRun(run);
    private static bool OzmaBossAlive(LocalRaidSharedRun run)=>LocalRaidOzmaModeRules.IsBossAlive(run);
    private static void CheckMap(LocalRaidSharedPlanningContext context,LocalRaidSharedRun run,bool entering)
    {
        if(context.Stage.Scope.RaidType!=7)return;
        var definition=OzmaDomainDefinition.Freeze(context.Program);
        if(OzmaBossRun(run))
        {
            var sanity=context.Mechanics.Sanity??throw Bad("Ozma boss map requires the actual current sanity roster");
            int minimum=OzmaSanityDefinition.Freeze(context.Program).Fields["THRONE OF THE CHAOS ENTER LIMIT"][0];
            // The guide phase opens its single throne dungeon directly. Only the ordinary phase drives symbol 216.
            bool throneOpen=context.Program.Mode==LocalRaidMode.Guide
                ?context.Stage.Dungeons.TryGetValue(new(checked((int)run.Prepared.Dungeon)),out var state)&&state==StageDungeonState.Open
                :context.Stage.Symbols.GetValueOrDefault(216)==1;
            if(!throneOpen)throw Bad("The current phase has not opened the Ozma throne");
            if(run.Members.Where(member=>member.Life!=LocalRaidSharedMemberLife.Exited)
                .Any(member=>!sanity.Members.TryGetValue(member.Identity.Uid,out var gauge)||gauge.Current<minimum))
                throw Bad("A member does not meet the Ozma throne sanity threshold");
        }
        var raw=definition.Move.SingleOrDefault(value=>(uint)value.Map.Value==run.Room.MapId);
        if(raw is not null)
        {
            if(raw.RawGate is 0 or 1)throw Bad("Source ego grids are personal scenes and cannot move an entire party");
            // Explicit server policy SharedPreparedOzmaGateV1; no claim to reconstruct additional commercial gate predicates.
            uint dungeon=raw.RawGate switch {2 when run.Room.MapId==100002915=>100000608,3 when run.Room.MapId==100002918=>100000609,_=>0};
            if(dungeon==0||run.Prepared.Dungeon!=dungeon||context.Stage.Scope.StageIndex!=1
                ||context.Stage.Dungeons.GetValueOrDefault(new(checked((int)dungeon)))!=StageDungeonState.Open)
                throw Bad("Prepared Ozma gate2/3 requires its exact actual open support dungeon and legal run navigation");
        }
        if(!entering&&context.BeforeRun is null)throw Bad("Map transition requires the original real run");
    }
}
