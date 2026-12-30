using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Actual shared source consumers. Prepared catalogs own resource IO; this service only reads their immutable products.</summary>
public sealed partial class LocalRaidSharedSourceServices:ILocalRaidSharedRuntimeServices,ILocalRaidSharedPersonalSceneServices
{
    private readonly ILocalRaidStageCatalog stages;
    private readonly ILocalRaidDungeonCatalog dungeons;
    private readonly Func<StageProgram,SirocoBossFormSourceBindings?> forms;
    private readonly Func<StageProgram,SirocoGateSourceBindings?> gates;
    private readonly Func<StageProgram,LocalRaidSharedOzmaNativeBindings?>? ozmaNative;
    private readonly Func<StageProgram,LocalRaidSharedOzmaPersonalBindings?>? ozmaPersonal;
    public TimeProvider Time {get;}
    public LocalRaidSharedSourceServices(ILocalRaidStageCatalog stages,ILocalRaidDungeonCatalog dungeons,
        Func<StageProgram,SirocoBossFormSourceBindings?> forms,Func<StageProgram,SirocoGateSourceBindings?> gates,TimeProvider? time=null,
        Func<StageProgram,LocalRaidSharedOzmaNativeBindings?>? ozmaNative=null,Func<StageProgram,LocalRaidSharedOzmaPersonalBindings?>? ozmaPersonal=null)
    {this.stages=stages;this.dungeons=dungeons;this.forms=forms;this.gates=gates;this.ozmaNative=ozmaNative;this.ozmaPersonal=ozmaPersonal;Time=time??TimeProvider.System;}
    public LocalRaidSharedOzmaPersonalBindings? GetPersonalBindings(StageProgram program)=>ozmaPersonal?.Invoke(program);
    private static InvalidDataException Bad(string text)=>new("Shared source: "+text);
    public StageProgram GetProgram(byte raidType,LocalRaidMode mode)=>stages.TryGet(raidType,mode,out var program)?program:throw Bad("No prepared source for this raid mode");
    public LocalRaidDungeonDefinition GetDungeon(byte raidType,LocalRaidMode mode,byte stage,uint dungeon)
        =>dungeons.TryGet(raidType,mode,stage,dungeon,out var prepared)?prepared:throw Bad("No prepared dedicated dungeon for this mode");
    public LocalRaidDungeonDefinition GetDungeon(byte raidType,LocalRaidMode mode,byte stage,uint dungeon,uint seed)
        =>GetDungeon(raidType,mode,stage,dungeon).ForSeed(seed);
    public StageProgram GetProgram(byte raidType)=>stages.TryGetOrdinary(raidType,out var program)?program:throw Bad("No prepared ordinary source");
    public LocalRaidDungeonDefinition GetDungeon(byte raidType,byte stage,uint dungeon)
        =>dungeons.TryGetOrdinary(raidType,stage,dungeon,out var prepared)?prepared:throw Bad("No prepared actual dedicated dungeon");
    public LocalRaidDungeonDefinition GetDungeon(byte raidType,byte stage,uint dungeon,uint seed)
        =>GetDungeon(raidType,stage,dungeon).ForSeed(seed);
    public bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram program,LocalRaidDungeonDefinition? dungeon)
    {
        if(program.RaidType is not (0 or 1 or 2 or 3 or 6 or 7)||StageRuntimeKernel.SourceIdentity(GetProgram(program.RaidType,program.Mode))!=StageRuntimeKernel.SourceIdentity(program))return false;
        if(program.RaidType==6&&(forms(program) is null||program.Mode!=LocalRaidMode.Guide&&gates(program) is null
            ||program.Mode==LocalRaidMode.Guide&&gates(program) is not null))return false;
        if(program.RaidType==7&&(ozmaNative?.Invoke(program) is not {} native||native.SourceIdentity!=StageRuntimeKernel.SourceIdentity(program)
            ||dungeon is not null&&LocalRaidOzmaModeRules.IsBossDungeon(dungeon)&&!native.Matches(dungeon)))return false;
        if(program.RaidType==7&&(GetPersonalBindings(program) is not {} personal||personal.SourceIdentity!=StageRuntimeKernel.SourceIdentity(program)))return false;
        if(program.Common.PhaseMax is <1 or >2||program.Common.PhaseTimeOverRaw.Length!=program.Common.PhaseMax||program.Common.PhaseTimeOverRaw.Any(value=>value<=0)
            ||program.Common.PhaseBreakTimeRaw<0||program.Common.StartDelayTimeRaw<0||program.Common.PhaseTotalTimeOverRaw is <=0)return false;
        try{for(byte phase=0;phase<program.Common.PhaseMax;phase++)_=DeathReturnDelay(program,phase,1);}
        catch(InvalidDataException){return false;}
        return dungeon is null||dungeon.Mode==program.Mode&&dungeon.RaidType==program.RaidType&&dungeon.Layout.Id==dungeon.Dungeon
            &&!dungeon.Layout.UsesOrdinaryRewards&&!dungeon.Layout.UsesOrdinaryMonsterDrops;
    }
    private static bool SourceFault(Exception error)=>error is OzmaDomainException or OzmaSanityException or PreyShipException or PreyAreaSpawnException or SirocoSharedHpException;
    public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext context)
    {
        try{return new(context,forms(context.Program),gates(context.Program),ozmaNative?.Invoke(context.Program));}
        catch(Exception error)when(SourceFault(error)){throw new InvalidDataException("Shared source rejected the exact prepared planning context",error);}
    }
    public bool Consumes(StageRuntimeRequest request)=>request is StageInitializedRequest or StageSymbolChangedRequest
        or StageSymbolPresenceRecordedRequest or StageDungeonStateChangedRequest or StageTimerScheduledRequest or StageTimerResetRequest
        or StageDungeonStateReservedRequest or StagePhaseClearedRequest or StageStorageOnlySymbolRequest or StageDomainSymbolValueRequest
        or StageDomainDungeonStateValueRequest or LocalRaidShipEffect or LocalRaidSanityEffect or LocalRaidSirocoFormEffect
        or LocalRaidPreyAreaEffect or LocalRaidSirocoSharedHpEffect or LocalRaidSharedScriptEffect or LocalRaidSharedKickRequest or LocalRaidSharedOzmaRequest
        or LocalRaidAntonHatcheryRequest or LocalRaidLukeActionRequest or LocalRaidFiendwarActionRequest;
    public static StageExecutionPlan FreezeForPublication(StageExecutionPlan plan)=>plan with
    {
        OrderedRequests=plan.OrderedRequests.Select<StageRuntimeRequest,StageRuntimeRequest>(request=>request switch
        {
            LocalRaidSharedScriptEffect value=>value with {Issuer=null,IssuedDelta=null,IssuedAction=null},LocalRaidSharedKickRequest value=>value with {Issuer=null,IssuedAction=null},
            LocalRaidSharedOzmaRequest value=>value with {Issuer=null,IssuedInput=null,IssuedPlan=null},LocalRaidSirocoSharedHpEffect value=>value with
                {Issuer=null,IssuedBefore=null,IssuedInput=null,IssuedPlan=null},
            LocalRaidAntonHatcheryRequest value=>value with {Issuer=null},LocalRaidLukeActionRequest value=>value with {Issuer=null},
            LocalRaidFiendwarActionRequest value=>value with {Issuer=null},_=>request
        }).ToImmutableArray()
    };
    internal static ImmutableDictionary<Guid,LocalRaidSharedRun> Runs(LocalRaidSharedPlanningContext context)
    {
        var runs=context.Runtime?.Runs??ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty;
        return context.ProposedRun is {} proposed?runs.SetItem(proposed.PartyId,proposed):runs;
    }
    internal static LocalRaidSharedRunFence Fence(LocalRaidSharedPlanningContext context,LocalRaidSharedRun run)
        =>new(context.Stage.Scope.RaidId,context.Runtime?.Generation??0,context.Stage.Scope.PhaseGeneration,run.PartyId,
            run.RunId,run.RoomGeneration,context.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
    internal static OzmaDomainFrame OzmaFrame(LocalRaidSharedPlanningContext context,ImmutableDictionary<int,int> symbols,long tick,OzmaDomainDefinition definition)
    {
        var runs=Runs(context).Values.Where(run=>run.Occupies&&!run.Cleared).OrderBy(run=>run.PartyId).Select(run=>new OzmaRegisteredRun(
            run.PartyId,run.RunId,run.RoomGeneration,new(checked((int)run.Prepared.Dungeon)),
            run.Members.Where(member=>member.Life!=LocalRaidSharedMemberLife.Exited).Select(member=>member.Identity.Uid).ToImmutableArray(),
            OzmaBossAlive(run)){NativePartyIndex=run.GroupNumber}).ToImmutableArray();
        return new(context.Stage.Scope,context.Stage.Version,context.Runtime?.Version??0,context.EvidenceId,new(tick,context.Utc.ToUnixTimeSeconds()),context.Mechanics.Members,runs,symbols);
    }
    public long? NextDue(LocalRaidSharedRuntime runtime)
    {
        var times=new List<long>();void Add(long? value){if(value is {} tick)times.Add(tick);}
        if(runtime.Stage.Scope.RaidType==2&&runtime.Mechanics.FiendwarDomain is {BatteryPausedAtTick:not null} fwPaused)
        {
            if(!runtime.Stage.Cleared)
            {
                foreach(var t in runtime.Stage.Timers.Values)
                    if(!FiendwarDomainPlanner.ShouldDeferTimer(fwPaused,t.Key))Add(t.DueTick);
                foreach(var d in runtime.Stage.DeferredStates)Add(d.DueTick);
            }
        }
        else Add(LocalRaidClockRules.NextDue(runtime.Stage));
        if(runtime.Mechanics.SharedSource is {} source){if(!runtime.Stage.Cleared)Add(source.PhaseDeadlineTick);Add(source.TotalDeadlineTick);Add(source.NextPhaseAtTick);Add(source.StartAtTick);}
        if(!runtime.Stage.Cleared&&runtime.Mechanics.Ship is {} ship)Add(checked(ship.LastMonotonicTick+runtime.Origin.TimestampFrequency));
        if(!runtime.Stage.Cleared&&runtime.Mechanics.AntonDomain?.NextShieldChargeAtTick is {} shieldTick)Add(shieldTick);
        if(!runtime.Stage.Cleared&&runtime.Stage.Scope.RaidType==2&&runtime.Mechanics.FiendwarDomain is {} fwDomain)
        {
            foreach(var eng in fwDomain.Engaged.Values)
            {
                if(runtime.Runs.TryGetValue(eng.PartyId,out var engRun)&&engRun.RunId==eng.RunId&&engRun.Occupies&&!engRun.Cleared
                    &&FiendwarDomainPlanner.FindArea(runtime.Reservation.Program,eng.AreaIndex) is {LimitTimeRaw:>0 and int limitSec})
                    Add(checked(eng.EnteredAtTick+(long)limitSec*runtime.Origin.TimestampFrequency));
            }
        }
        if(!runtime.Stage.Cleared&&runtime.Mechanics.Sanity is {} sanity){Add(sanity.NextAlwaysTick);Add(sanity.NextRecoveryTick);Add(sanity.RecoveryUntilTick);}
        foreach(var disconnected in runtime.DisconnectedMembers.Values)Add(disconnected.DeadlineTick);
        foreach(var run in runtime.Runs.Values)
        {
            if(!runtime.Stage.Cleared)Add(PartyDeathDeadline(run,runtime.Reservation.Program,runtime.Stage.Scope.StageIndex,runtime.Origin.TimestampFrequency));
            if(!runtime.Stage.Cleared&&run.Occupies&&run.Cleared&&run.ClearedAtTick is {} clearedAt
                &&ClearReturnDelay(runtime.Reservation.Program,runtime.Stage.Scope.StageIndex,run.Prepared.Dungeon,runtime.Origin.TimestampFrequency) is {} clearDelay)
                Add(checked(clearedAt+clearDelay));
        }
        return times.Count==0?null:times.Min();
    }
    public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext context,StageExecutionPlan plan,
        LocalRaidMechanicsSnapshot materializedMechanics)
    {
        try{return MaterializeCore(context,plan,materializedMechanics);}
        catch(Exception error)when(SourceFault(error)){throw new InvalidDataException("Shared source rejected the exact current materialization",error);}
    }
    private LocalRaidSharedSourceMaterialization MaterializeCore(LocalRaidSharedPlanningContext context,StageExecutionPlan plan,
        LocalRaidMechanicsSnapshot materializedMechanics,bool recordReturnCooldown=true)
    {
        if(plan.Scope!=context.Stage.Scope||plan.ExpectedVersion!=context.Stage.Version||plan.EvidenceId!=context.EvidenceId
            ||materializedMechanics.Scope!=plan.Scope)throw Bad("Materializer left its exact current VM operation");
        var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();var runs=Runs(context);var nextStage=plan.After;
        var kicked=new List<(LocalRaidSharedRun Run,StageKickPolicy Policy)>();
        var mechanics=materializedMechanics;var source=mechanics.SharedSource??SourceSnapshot(context);
        if(source.Scope!=plan.Scope)throw Bad("Shared mechanics source scope changed");
        bool initialAntonBarrierBroken=context.Mechanics.AntonDomain?.BarrierBrokenSymbol111==true;
        bool lukeFailPhase=false;bool antonReopenOrFail=false;bool lukePhaseFail=false;bool lukeFurnaceDetonated=false;bool fiendwarFail=false;
        var hiddenDungeons=new HashSet<uint>();var furnaceGaveUpRunIds=new HashSet<Guid>();
        (int Key,int Value)? bonusNative=null;
        if(context.Kind==LocalRaidSharedRuntimeEventKind.SourceSymbol&&context.SourceSymbol is {} srcInput&&context.BeforeRun is {} srcRun)
        {
            if(plan.Scope.RaidType==0&&AntonDomainPlanner.TryResolveSourceSymbol(context.Program,nextStage,srcRun,srcInput.Key,srcInput.Value,srcInput.Mode,out int? aKey,out _,out var aBonus)&&aKey is null&&aBonus is not null)
                bonusNative=aBonus;
            else if(plan.Scope.RaidType==1&&LukeDomainPlanner.TryResolveSourceSymbol(context.Program,nextStage,srcRun,srcInput.Key,srcInput.Value,srcInput.Mode,out int? lKey,out _,out var lBonus)&&lKey is null&&lBonus is not null)
                bonusNative=lBonus;
        }
        if(context.Kind==LocalRaidSharedRuntimeEventKind.Revival&&plan.Scope.RaidType==7)
        {
            var actual=context.ProposedRun??throw Bad("No actual revived run");var actor=context.Member??throw Bad("No actual revived member");
            var old=context.BeforeRun?.Members.SingleOrDefault(member=>member.Identity==actor)??throw Bad("No actual before death cycle");
            var claim=actual.RevivalBudget?.Claims.Values.SingleOrDefault(value=>value.Identity==actor&&value.DeathCycle==old.DeathCycle
                &&value.Status==LocalRaidSharedRevivalClaimStatus.Confirmed)??throw Bad("No confirmed current-cycle coin claim");
            if(!source.RevivalSanityReceipts.Contains(claim.ClaimId))
            {
                var sanity=mechanics.Sanity??throw Bad("No actual sanity roster");var definition=OzmaSanityDefinition.Freeze(context.Program);
                var advanced=new OzmaSanityPlanner().Plan(definition,sanity,new(plan.Scope,sanity.Version,claim.ClaimId,context.Tick,mechanics.Members,[]),OzmaSanityPolicy.LocalSeconds(context.TimestampFrequency));
                var beforeGauge=advanced.After.Members[actor.Uid];int amount=definition.Fields["REVIVAL COIN"][0];
                var afterGauge=beforeGauge with {Current=Math.Min(beforeGauge.Max,checked(beforeGauge.Current+amount))};
                mechanics=mechanics with {Sanity=advanced.After with {Members=advanced.After.Members.SetItem(actor.Uid,afterGauge)}};
                source=source with {RevivalSanityReceipts=source.RevivalSanityReceipts.Add(claim.ClaimId)};
                effects.Add(new LocalRaidSharedSanityCoinEffect(plan.Scope,context.EvidenceId,claim.ClaimId,actor.Uid,amount,beforeGauge,afterGauge));
            }
        }
        foreach(var request in plan.OrderedRequests)
        {
            switch(request)
            {
                case LocalRaidSharedScriptEffect script:
                    if(script.Delta.Before==script.Delta.After)Native(script.Delta.Symbol,script.Delta.Before,script.Delta.After,true);
                    if(script.Delta.Symbol.Name=="KICK OUT CHARACTER"&&script.Delta.After==1)
                    {
                        bool deferFinal=plan.Scope is {RaidType:6,StageIndex:1}
                            &&HasPendingSirocoTerminalReady(context,nextStage,mechanics with {SharedSource=source},runs);
                        foreach(var run in runs.Values.Where(run=>run.Occupies
                            &&(!deferFinal||!LocalRaidSirocoModeSource.IsFinal(context.Program.Mode,run.Prepared.Dungeon))).ToArray())
                            RetireRun(run,StageKickPolicy.NoPenalty);
                    }
                    if(script.Delta.Symbol.Name=="KILL ALL CHARACTER"&&script.Delta.After==1)
                    {
                        if(plan.Scope.RaidType is 0 or 1)break;
                        foreach(var run in runs.Values.Where(run=>run.Occupies).ToArray())
                        {
                            var members=run.Members.Select(member=>
                            {
                                if(member.Life is LocalRaidSharedMemberLife.Exited or LocalRaidSharedMemberLife.Dead)return member;
                                uint cycle=checked(member.DeathCycle+1);
                                effects.Add(new LocalRaidSharedPlayerDeathEffect(plan.Scope,context.EvidenceId,Fence(context,run),
                                    LocalRaidSharedAdmissionRules.Identity(member.Identity),context.Tick,cycle,"source-kill-all-character"));
                                return member with {Life=LocalRaidSharedMemberLife.Dead,DeathAtTick=context.Tick,DeathCycle=cycle};
                            }).ToImmutableArray();
                            runs=runs.SetItem(run.PartyId,run with {Members=members});
                        }
                    }
                    if(plan.Scope.RaidType==0&&script.Delta.Symbol.Name is "1PHASE FAIL" or "MOVIE NAVIGUN FAIL"&&script.Delta.After==1)antonReopenOrFail=true;
                    if(plan.Scope.RaidType==1&&script.Delta.Symbol.Name=="1PHASE FAIL"&&script.Delta.After==1)lukePhaseFail=true;
                    break;
                case LocalRaidSharedKickRequest kick:
                    bool deferSirocoFinalKick=plan.Scope is {RaidType:6,StageIndex:1}&&kick.SourceAction.Policy!=StageKickPolicy.Clear
                        &&LocalRaidSirocoModeSource.IsFinal(context.Program.Mode,(uint)kick.SourceAction.Dungeon.Value)
                        &&HasPendingSirocoTerminalReady(context,nextStage,mechanics with {SharedSource=source},runs);
                    if(!deferSirocoFinalKick)
                        foreach(var run in runs.Values.Where(run=>run.Occupies&&run.Prepared.Dungeon==(uint)kick.SourceAction.Dungeon.Value).ToArray())RetireRun(run,kick.SourceAction.Policy);
                    break;
                case LocalRaidAntonHatcheryRequest antonHatchery:
                    mechanics=mechanics with {AntonDomain=antonHatchery.After};
                    break;
                case LocalRaidLukeActionRequest lukeAction:
                    mechanics=mechanics with {LukeDomain=lukeAction.After};
                    if(lukeAction.FailPhase)lukeFailPhase=true;
                    break;
                case LocalRaidFiendwarActionRequest fiendwarAction:
                    mechanics=mechanics with {FiendwarDomain=fiendwarAction.After};
                    if(fiendwarAction.FailFiendwar)fiendwarFail=true;
                    break;
                case LocalRaidSharedOzmaRequest ozma:
                    foreach(var pattern in ozma.Plan.Effects)
                    {
                        var targets=ImmutableArray.CreateBuilder<LocalRaidSharedRunFence>();
                        foreach(var target in pattern.Targets)
                        {
                            if(!runs.TryGetValue(target.PartyId,out var run)||run.RunId!=target.RunId||run.RoomGeneration!=target.Version
                                ||!run.Occupies||run.Cleared)throw Bad("Ozma pattern target left its exact registered run/version");
                            var old=run.Source??new(0,ImmutableDictionary<int,int>.Empty,[]);
                            if(old.Patterns.Any(value=>value.OperationId==pattern.OperationId))throw Bad("Pattern operation was already consumed by the actual run");
                            runs=runs.SetItem(run.PartyId,run with {Source=old with {Version=checked(old.Version+1),Patterns=old.Patterns.Add(pattern)}});
                            targets.Add(Fence(context,run));
                        }
                        effects.Add(new LocalRaidSharedPatternEffect(plan.Scope,context.EvidenceId,pattern,targets.ToImmutable()));
                    }
                    break;
                case StageSymbolChangedRequest symbol:
                    Native(symbol.Symbol,symbol.Before,symbol.After,false);
                    if(plan.Scope is {RaidType:0,StageIndex:0}&&symbol.Symbol.Name is "1PHASE FAIL" or "MOVIE NAVIGUN FAIL"&&symbol.After==1)antonReopenOrFail=true;
                    if(plan.Scope is {RaidType:0,StageIndex:1}&&symbol.Symbol.Key==110)
                    {
                        var aDom=mechanics.AntonDomain??AntonDomainPlanner.Create(plan.Scope,context.Runtime?.Origin.OwnerSeed??0);
                        mechanics=mechanics with {AntonDomain=AntonDomainPlanner.OnBarrierChanged(aDom,symbol.After,context.Tick,context.TimestampFrequency)};
                    }
                    if(plan.Scope is {RaidType:1,StageIndex:0})
                    {
                        if(symbol.Symbol.Name=="1PHASE FAIL"&&symbol.After==1)lukePhaseFail=true;
                        if(symbol.Symbol.Key is 117 or 118 or 119&&symbol.After>symbol.Before&&context.BeforeRun is {} sanctumRun&&mechanics.LukeDomain is {} ld)
                        {
                            int add=symbol.After-symbol.Before;
                            int prevContrib=ld.RunSanctumContributions.GetValueOrDefault(sanctumRun.RunId);
                            mechanics=mechanics with {LukeDomain=ld with {RunSanctumContributions=ld.RunSanctumContributions.SetItem(sanctumRun.RunId,prevContrib+add)}};
                        }
                    }
                    if(plan.Scope is {RaidType:1,StageIndex:1}&&mechanics.LukeDomain is {} p2Luke)
                    {
                        if(symbol.Symbol.Key==138)
                        {
                            bool broken113=symbol.After==0&&symbol.Before>0&&!nextStage.Cleared&&nextStage.Dungeons.GetValueOrDefault(new(5063))!=StageDungeonState.Hidden;
                            if(p2Luke.LightBarrierBroken113!=broken113)
                            {
                                mechanics=mechanics with {LukeDomain=p2Luke with {LightBarrierBroken113=broken113}};
                                Native(LukeDomainPlanner.LightBarrier113,broken113?0:1,broken113?1:0,true);
                            }
                        }
                        else if(symbol.Symbol.Key==139)
                        {
                            if(symbol.After==2&&symbol.Before!=2)lukeFurnaceDetonated=true;
                            bool broken114=symbol.After==0&&symbol.Before>0&&!nextStage.Cleared&&nextStage.Dungeons.GetValueOrDefault(new(5066))!=StageDungeonState.Hidden;
                            if(p2Luke.DarkBarrierBroken114!=broken114)
                            {
                                mechanics=mechanics with {LukeDomain=p2Luke with {DarkBarrierBroken114=broken114}};
                                Native(LukeDomainPlanner.DarkBarrier114,broken114?0:1,broken114?1:0,true);
                            }
                        }
                    }
                    break;
                case StageDungeonStateChangedRequest dgnState:
                    if(plan.Scope.RaidType is 0 or 1&&dgnState.After==StageDungeonState.Hidden)hiddenDungeons.Add((uint)dgnState.Dungeon.Value);
                    break;
                case LocalRaidSirocoSharedHpEffect shared:
                    foreach(var value in shared.Plan.Effects.Where(value=>value.Delta.Before==value.Delta.After))
                        Native(value.Delta.Symbol,value.Delta.Before,value.Delta.After,true);
                    break;
                case StagePhaseClearedRequest:
                    bool hardTimerClear=plan.Scope is {RaidType:6,StageIndex:1}&&context.Program.Mode==LocalRaidMode.Hard
                        &&context.Kind!=LocalRaidSharedRuntimeEventKind.SirocoTerminal&&nextStage.Symbols.GetValueOrDefault(226)<=0;
                    foreach(var run in runs.Values.Where(run=>run.Occupies).ToArray())
                        RetireRun(run,hardTimerClear&&LocalRaidSirocoModeSource.IsFinal(context.Program.Mode,run.Prepared.Dungeon)
                            ?StageKickPolicy.Clear:StageKickPolicy.NoPenalty);
                    byte? next=plan.Scope.StageIndex+1<context.Program.Common.PhaseMax?(byte)(plan.Scope.StageIndex+1):null;
                    long at=checked(context.Tick+(long)PhaseBreakSeconds(context.Program)*context.TimestampFrequency);
                    source=source with {NextPhaseAtTick=next is null?null:at};effects.Add(new LocalRaidSharedPhaseEffect(plan.Scope,context.EvidenceId,next,at));
                    if(next is null)return End(LocalRaidSharedEndReason.Completed);
                    break;
            }
        }
        if(lukeFailPhase||fiendwarFail)return End(LocalRaidSharedEndReason.PhaseTimeLimit);
        if(plan.Scope is {RaidType:0,StageIndex:1})
        {
            if(context.Kind==LocalRaidSharedRuntimeEventKind.Enter&&context.ProposedRun is {} enterRun&&runs.TryGetValue(enterRun.PartyId,out var liveEnter)&&liveEnter.Occupies)
            {
                int val111=mechanics.AntonDomain?.BarrierBrokenSymbol111==true?1:0;
                var old=liveEnter.Source??new(0,ImmutableDictionary<int,int>.Empty,[]);
                runs=runs.SetItem(liveEnter.PartyId,liveEnter with {Source=old with {Version=checked(old.Version+1),NativeSymbols=old.NativeSymbols.SetItem(111,val111)}});
            }
            bool nowAntonBarrierBroken=mechanics.AntonDomain?.BarrierBrokenSymbol111==true;
            if(initialAntonBarrierBroken!=nowAntonBarrierBroken)
                Native(AntonDomainPlanner.NativeBarrier111,initialAntonBarrierBroken?1:0,nowAntonBarrierBroken?1:0,true);
        }
        if(plan.Scope is {RaidType:1,StageIndex:1}&&context.Kind==LocalRaidSharedRuntimeEventKind.Enter
            &&context.ProposedRun is {} lukeEnter&&runs.TryGetValue(lukeEnter.PartyId,out var liveLukeEnter)&&liveLukeEnter.Occupies)
        {
            int val113=mechanics.LukeDomain?.LightBarrierBroken113==true?1:0;
            int val114=mechanics.LukeDomain?.DarkBarrierBroken114==true?1:0;
            var old=liveLukeEnter.Source??new(0,ImmutableDictionary<int,int>.Empty,[]);
            runs=runs.SetItem(liveLukeEnter.PartyId,liveLukeEnter with {Source=old with {Version=checked(old.Version+1),
                NativeSymbols=old.NativeSymbols.SetItem(113,val113).SetItem(114,val114)}});
        }
        if(bonusNative is { } nativeBonus)
            Native(new StageSymbol(nativeBonus.Key,$"NATIVE_{nativeBonus.Key}"),runs.Values.Where(r=>r.Occupies).Select(r=>r.Source?.NativeSymbols.GetValueOrDefault(nativeBonus.Key)??0).FirstOrDefault(),nativeBonus.Value,true);
        if(plan.Scope.RaidType is 0 or 1&&!nextStage.Cleared)
        {
            if(lukeFurnaceDetonated)
                foreach(var run in runs.Values.Where(r=>r.Occupies&&!r.Cleared&&r.Prepared.Dungeon is 5061 or 5062).ToArray())
                {
                    furnaceGaveUpRunIds.Add(run.RunId);
                    RetireRun(run,StageKickPolicy.NoPenalty);
                }
            if(hiddenDungeons.Count>0)
                foreach(var run in runs.Values.Where(r=>r.Occupies&&!r.Cleared&&hiddenDungeons.Contains(r.Prepared.Dungeon)).ToArray())
                    RetireRun(run,StageKickPolicy.NoPenalty);
            if(antonReopenOrFail)
                foreach(var run in runs.Values.Where(r=>r.Occupies&&!r.Cleared&&(plan.Scope.StageIndex==0||r.Prepared.Dungeon is >=212 and <=216)).ToArray())
                    RetireRun(run,StageKickPolicy.NoPenalty);
            if(lukePhaseFail)
                foreach(var run in runs.Values.Where(r=>r.Occupies&&!r.Cleared&&plan.Scope.StageIndex==0).ToArray())
                    RetireRun(run,StageKickPolicy.NoPenalty);
        }
        if(plan.Scope.RaidType==2&&!nextStage.Cleared&&mechanics.FiendwarDomain is {} fwDom)
        {
            if(!fwDom.PendingOverrunRunIds.IsEmpty)
                foreach(var run in runs.Values.Where(r=>r.Occupies&&!r.Cleared&&fwDom.PendingOverrunRunIds.Contains(r.RunId)).ToArray())
                    RetireRun(run,StageKickPolicy.NoPenalty);
            if(context.Kind==LocalRaidSharedRuntimeEventKind.Enter&&context.ProposedRun is {} enterRun&&runs.TryGetValue(enterRun.PartyId,out var liveEnter)&&liveEnter.Occupies
                &&FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDom,liveEnter) is {} enterArea&&!fwDom.Engaged.ContainsKey(enterArea.Index))
            {
                FiendwarDomainPlanner.CanEnterAreaDungeon(context.Program,nextStage,fwDom,enterArea,out byte tType,out bool isFac);
                var uids=liveEnter.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited).Select(m=>m.Identity.Uid);
                fwDom=FiendwarDomainPlanner.ApplyEngagement(fwDom,enterArea.Index,liveEnter.PartyId,liveEnter.RunId,tType,isFac,uids,context.Tick);
                mechanics=mechanics with {FiendwarDomain=fwDom};
                if(!nextStage.Dungeons.ContainsKey(new(enterArea.DungeonId)))
                {
                    var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerAreaEventFact(StageAreaEventKind.StateChanged,enterArea.Index));
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;fwDom=mechanics.FiendwarDomain??fwDom;
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)return applied with {Effects=effects.ToImmutable()};
                }
            }
            if(context.Kind==LocalRaidSharedRuntimeEventKind.Clear&&(context.ProposedRun??context.BeforeRun) is {} clearRun
                &&FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDom,clearRun) is {} clearArea)
            {
                var uids=clearRun.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited).Select(m=>m.Identity.Uid);
                fwDom=FiendwarDomainPlanner.FinishBattle(context.Program,fwDom,nextStage,clearArea.Index,clearRun.RunId,true,uids,
                    context.Tick,context.TimestampFrequency,out _,out var symUpdates);
                mechanics=mechanics with {FiendwarDomain=fwDom};
                foreach(var (symKey,symVal) in symUpdates)
                {
                    if(nextStage.Symbols.GetValueOrDefault(symKey)!=symVal&&context.Program.Symbols.Values.Any(s=>s.Key==symKey))
                    {
                        var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerSymbolValue(Symbol(context.Program,symKey),symVal));
                        nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;fwDom=mechanics.FiendwarDomain??fwDom;
                        if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)return applied with {Effects=effects.ToImmutable()};
                    }
                }
                if(context.Program.Mode==LocalRaidMode.Normal&&FiendwarDomainPlanner.IsBossArea(clearArea)&&!nextStage.Cleared)
                {
                    int topS=nextStage.Symbols.GetValueOrDefault(92),botS=nextStage.Symbols.GetValueOrDefault(93);
                    if((topS==10&&botS is 1 or 4 or 9||botS==10&&topS is 1 or 4 or 9)&&(context.Runtime?.CombatParties.Length??1)<=1)
                    {
                        int otherSym=topS==10?93:92;
                        var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerSymbolValue(Symbol(context.Program,otherSym),10));
                        nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;fwDom=mechanics.FiendwarDomain??fwDom;
                        if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)return applied with {Effects=effects.ToImmutable()};
                    }
                }
                if(!nextStage.Dungeons.ContainsKey(new(clearArea.DungeonId)))
                {
                    var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerAreaEventFact(StageAreaEventKind.StateChanged,clearArea.Index));
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;fwDom=mechanics.FiendwarDomain??fwDom;
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)return applied with {Effects=effects.ToImmutable()};
                }
            }
            if(context.Kind is LocalRaidSharedRuntimeEventKind.Return or LocalRaidSharedRuntimeEventKind.Retire
                &&context.BeforeRun is {Entered:true,Cleared:false} leftFw
                &&(!runs.TryGetValue(leftFw.PartyId,out var liveLeft)||liveLeft.Members.All(m=>m.Life==LocalRaidSharedMemberLife.Exited))
                &&FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDom,leftFw) is {} leftArea)
            {
                var uids=leftFw.Members.Select(m=>m.Identity.Uid);
                fwDom=FiendwarDomainPlanner.FinishBattle(context.Program,fwDom,nextStage,leftArea.Index,leftFw.RunId,false,uids,
                    context.Tick,context.TimestampFrequency,out _,out _);
                mechanics=mechanics with {FiendwarDomain=fwDom};
            }
            if(!nextStage.Cleared&&mechanics.FiendwarDomain is {} batFw)
            {
                bool batteryActive=nextStage.Symbols.GetValueOrDefault(82)!=0;
                if(batteryActive&&batFw.BatteryPausedAtTick is null)
                    mechanics=mechanics with {FiendwarDomain=batFw with {BatteryPausedAtTick=context.Tick}};
                else if(!batteryActive&&batFw.BatteryPausedAtTick is {} pausedAt)
                {
                    mechanics=mechanics with {FiendwarDomain=batFw with {BatteryPausedAtTick=null}};
                    var shiftMap=ImmutableDictionary.CreateBuilder<StageTimerKey,long>();
                    foreach(var t in nextStage.Timers.Values)
                    {
                        if(!FiendwarDomainPlanner.IsPausableTimer(t.Key)||t.Key.RawA<2)continue;
                        long started=checked(t.DueTick-(long)t.RawDuration*context.TimestampFrequency);
                        long from=Math.Max(pausedAt,started);
                        long delta=Math.Max(0L,context.Tick-from);
                        if(delta>0)shiftMap[t.Key]=checked(t.DueTick+delta);
                    }
                    if(shiftMap.Count>0)
                    {
                        var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerTimerShiftFact(shiftMap.ToImmutable()));
                        nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                        if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Scope!=context.Stage.Scope||nextStage.Cleared)
                            return applied with {Effects=effects.ToImmutable()};
                    }
                }
            }
            if(!nextStage.Cleared&&context.Program.Mode==LocalRaidMode.Normal)
            {
                int topS=nextStage.Symbols.GetValueOrDefault(92);
                int botS=nextStage.Symbols.GetValueOrDefault(93);
                if((topS==4&&botS==1||botS==4&&topS==1)&&(context.Runtime?.CombatParties.Length??1)<=1)
                {
                    int mirrorKey=topS==4?93:92;
                    var applied=RunFiendwarFact(context,nextStage,mechanics,runs,effects,new StageOwnerSymbolValue(Symbol(context.Program,mirrorKey),4));
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)
                        return applied with {Effects=effects.ToImmutable()};
                }
            }
        }
        if(recordReturnCooldown&&context.Kind is LocalRaidSharedRuntimeEventKind.Return or LocalRaidSharedRuntimeEventKind.Retire
            &&!nextStage.Cleared&&context.BeforeRun is {Entered:true,Cleared:false} leftBefore
            &&context.ProposedRun is not {AreaTransition:true})
        {
            var afterRun=context.ProposedRun??runs.GetValueOrDefault(leftBefore.PartyId);
            var newlyExited=leftBefore.Members
                .Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited
                    &&(afterRun is null||afterRun.RunId!=leftBefore.RunId
                        ||afterRun.Members.SingleOrDefault(after=>after.Identity==m.Identity) is null or {Life:LocalRaidSharedMemberLife.Exited}))
                .Select(m=>m.Identity.Uid);
            source=RecordRetryCooldown(context.Program,plan.Scope.StageIndex,leftBefore.Prepared.Dungeon,
                newlyExited,context.Tick,context.TimestampFrequency,source);
        }
        source=source with {Version=checked(source.Version+1)};mechanics=mechanics with {SharedSource=source};
        if(!nextStage.Cleared&&kicked.Count>0)
        {
            if(kicked.Count>64)throw Bad("Kicked-out source work exceeds the actual bounded raid party count");
            foreach(var (previous,policy) in kicked)
            {
                if(!previous.Cleared&&policy==StageKickPolicy.Normal)
                {
                    var kickedUids=previous.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited).Select(m=>m.Identity.Uid);
                    source=RecordRetryCooldown(context.Program,plan.Scope.StageIndex,previous.Prepared.Dungeon,kickedUids,context.Tick,context.TimestampFrequency,source);
                    mechanics=mechanics with {SharedSource=source};
                }
                if(plan.Scope.RaidType==2&&mechanics.FiendwarDomain is {} fwKick&&!previous.Cleared
                    &&FiendwarDomainPlanner.ResolveRunArea(context.Program,fwKick,previous) is {} kickArea)
                {
                    var kickUids=previous.Members.Select(m=>m.Identity.Uid);
                    mechanics=mechanics with {FiendwarDomain=FiendwarDomainPlanner.FinishBattle(context.Program,fwKick,nextStage,
                        kickArea.Index,previous.RunId,false,kickUids,context.Tick,context.TimestampFrequency,out _,out _)};
                }
                bool sirocoKickGiveUp=plan.Scope.RaidType==6&&!previous.Cleared&&policy is StageKickPolicy.Normal or StageKickPolicy.NoPenalty;
                var applied=RunLifecycle(context,nextStage,mechanics,runs,previous,
                    furnaceGaveUpRunIds.Contains(previous.RunId)||sirocoKickGiveUp?StageDungeonEventKind.GaveUp:StageDungeonEventKind.KickedOut);
                nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                effects.AddRange(applied.Effects);
                if(applied.Phase==LocalRaidSharedRuntimePhase.Ended)return applied with {Effects=effects.ToImmutable()};
                if(nextStage.Cleared)break;
                source=mechanics.SharedSource??source;
            }
            source=mechanics.SharedSource??source;
        }
        if(context.Kind==LocalRaidSharedRuntimeEventKind.Clear&&plan.Scope is {RaidType:0,StageIndex:1}
            &&(context.ProposedRun??context.BeforeRun)?.Prepared.Dungeon==218&&!nextStage.Cleared
            &&nextStage.Symbols.GetValueOrDefault(110)>0)
        {
            var shieldStep=context with {Kind=LocalRaidSharedRuntimeEventKind.SourceSymbol,Stage=nextStage,Mechanics=mechanics,
                Runtime=context.Runtime is null?null:context.Runtime with {Stage=nextStage,Mechanics=mechanics,Runs=runs},
                BeforeRun=null,ProposedRun=null,EvidenceId=Guid.NewGuid(),SourceSymbol=null};
            var shieldPlanner=CreatePlanner(shieldStep);var shieldDeps=Dependencies(context.Program,shieldPlanner,context.TimestampFrequency);
            var shieldPlan=new StageRuntimeKernel().Plan(context.Program,nextStage,
                new(nextStage.Scope,nextStage.Version,context.Tick,shieldStep.EvidenceId,new StageOwnerSymbolValue(Symbol(context.Program,110),0)),shieldDeps);
            var shieldApplied=MaterializeExternal(shieldStep,shieldPlan,shieldPlanner.Materialize(shieldPlan,shieldDeps));
            nextStage=shieldApplied.Stage;mechanics=shieldApplied.Mechanics;runs=shieldApplied.Runs;
            effects.Add(new LocalRaidSharedVmStepEffect(shieldPlan.Scope,shieldStep.EvidenceId,FreezeForPublication(shieldPlan)));
            effects.AddRange(shieldApplied.Effects);
            source=mechanics.SharedSource??source;
        }
        if(context.Kind is LocalRaidSharedRuntimeEventKind.Clock or LocalRaidSharedRuntimeEventKind.PhaseBreakSkipped)
        {
            bool clearReturned=false;
            foreach(var run in runs.Values.Where(run=>run.Occupies).ToArray())
            {
                if(run.Cleared&&!nextStage.Cleared&&run.ClearedAtTick is {} clearedAt
                    &&ClearReturnDelay(context.Program,plan.Scope.StageIndex,run.Prepared.Dungeon,context.TimestampFrequency) is {} clearDelay
                    &&context.Tick>=checked(clearedAt+clearDelay))
                {
                    var returnedMembers=run.Members.Select(member=>
                    {
                        if(member.Life==LocalRaidSharedMemberLife.Exited)return member;
                        effects.Add(new LocalRaidSharedReturnEffect(plan.Scope,context.EvidenceId,Fence(context,run),LocalRaidSharedAdmissionRules.Identity(member.Identity),"source-clear-return",context.Tick));
                        return member with {Life=LocalRaidSharedMemberLife.Exited};
                    }).ToImmutableArray();
                    runs=runs.SetItem(run.PartyId,run with {Members=returnedMembers,Phase=LocalDungeonPhase.Idle});
                    clearReturned=true;
                    continue;
                }
                if(nextStage.Cleared||PartyDeathDeadline(run,context.Program,plan.Scope.StageIndex,context.TimestampFrequency) is not {} deadline
                    ||context.Tick<deadline)continue;
                var deathExited=new List<ushort>();
                var members=run.Members.Select(member=>
                {
                    if(member.Life==LocalRaidSharedMemberLife.Exited)return member;
                    deathExited.Add(member.Identity.Uid);
                    effects.Add(new LocalRaidSharedReturnEffect(plan.Scope,context.EvidenceId,Fence(context,run),LocalRaidSharedAdmissionRules.Identity(member.Identity),"source-death-return",context.Tick));
                    return member with {Life=LocalRaidSharedMemberLife.Exited};
                }).ToImmutableArray();
                if(deathExited.Count>0&&!run.Cleared&&!nextStage.Cleared)
                {
                    source=RecordRetryCooldown(context.Program,plan.Scope.StageIndex,run.Prepared.Dungeon,deathExited,context.Tick,context.TimestampFrequency,source);
                    mechanics=mechanics with {SharedSource=source};
                }
                runs=runs.SetItem(run.PartyId,run with {Members=members,
                    Phase=members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited)?LocalDungeonPhase.Idle:run.Phase,
                    PendingSirocoTerminal=members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited)?null:run.PendingSirocoTerminal});
                if(members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited)&&!run.Cleared&&!nextStage.Cleared)
                {
                    if(plan.Scope.RaidType==2&&mechanics.FiendwarDomain is {} fwRet&&FiendwarDomainPlanner.ResolveRunArea(context.Program,fwRet,run) is {} retArea)
                    {
                        var retUids=run.Members.Select(m=>m.Identity.Uid);
                        mechanics=mechanics with {FiendwarDomain=FiendwarDomainPlanner.FinishBattle(context.Program,fwRet,nextStage,
                            retArea.Index,run.RunId,false,retUids,context.Tick,context.TimestampFrequency,out _,out _)};
                    }
                    var applied=RunLifecycle(context,nextStage,mechanics,runs,run,StageDungeonEventKind.GaveUp);
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;effects.AddRange(applied.Effects);
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended)return applied with {Effects=effects.ToImmutable()};
                    source=mechanics.SharedSource??source;
                }
            }
            if(clearReturned&&plan.Scope.RaidType==3&&!nextStage.Cleared)
                mechanics=ObservePrey(context with {Stage=nextStage,Mechanics=mechanics,
                    Runtime=context.Runtime is null?null:context.Runtime with {Stage=nextStage,Mechanics=mechanics,Runs=runs},
                    BeforeRun=null,ProposedRun=null,EvidenceId=Guid.NewGuid()},mechanics);
            source=mechanics.SharedSource??source;
            if(source.TotalDeadlineTick is {} total&&context.Tick>=total)return End(LocalRaidSharedEndReason.TotalTimeLimit);
            if(!nextStage.Cleared&&context.Tick>=source.PhaseDeadlineTick)
            {
                if(plan.Scope is {RaidType:1,StageIndex:0})
                {
                    var endStep=context with {Stage=nextStage,Mechanics=mechanics,
                        Runtime=context.Runtime is null?null:context.Runtime with {Stage=nextStage,Mechanics=mechanics,Runs=runs},
                        BeforeRun=null,ProposedRun=null,EvidenceId=Guid.NewGuid(),SourceSymbol=null};
                    var endPlanner=CreatePlanner(endStep);var endDeps=Dependencies(context.Program,endPlanner,context.TimestampFrequency);
                    var endPlan=new StageRuntimeKernel().Plan(context.Program,nextStage,
                        new(nextStage.Scope,nextStage.Version,context.Tick,endStep.EvidenceId,new StageOwnerPhaseEndedFact(0)),endDeps);
                    var endApplied=MaterializeExternal(endStep,endPlan,endPlanner.Materialize(endPlan,endDeps));
                    nextStage=endApplied.Stage;mechanics=endApplied.Mechanics;runs=endApplied.Runs;
                    effects.Add(new LocalRaidSharedVmStepEffect(endPlan.Scope,endStep.EvidenceId,FreezeForPublication(endPlan)));
                    effects.AddRange(endApplied.Effects);
                    if(endApplied.Phase==LocalRaidSharedRuntimePhase.Ended)return endApplied with {Effects=effects.ToImmutable()};
                }
                return End(LocalRaidSharedEndReason.PhaseTimeLimit);
            }
            if(source.StartAtTick is {} start&&context.Tick>=start)
            {
                if(plan.Scope.RaidType==3)return StartPrey(context,nextStage,mechanics,runs,effects);
                source=source with {PreparationStarted=true,StartAtTick=null};mechanics=mechanics with {SharedSource=source};
            }
            if(source.NextPhaseAtTick is {} due&&context.Tick>=due)return NextPhase(context,nextStage,mechanics,runs,effects);
            if(nextStage.Cleared)return new(nextStage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());
            var periodic=AdvancePeriodic(context,nextStage,mechanics,runs,effects);
            nextStage=periodic.Stage;mechanics=periodic.Mechanics;runs=periodic.Runs;
            if(periodic.Phase==LocalRaidSharedRuntimePhase.Ended)return periodic;
            source=mechanics.SharedSource??source;
            if(mechanics.Ship is {Hp:<=0})return End(LocalRaidSharedEndReason.ShipDepleted);
        }
        if(!nextStage.Cleared&&nextStage.Scope.RaidType==6&&context.Program.Mode is LocalRaidMode.Normal or LocalRaidMode.Hard)
        {
            if(nextStage.Scope.StageIndex==0)
            {
                if(context.Kind==LocalRaidSharedRuntimeEventKind.Activation&&gates(context.Program) is {Bindings.Length:4} initGates
                    &&initGates.Bindings.All(b=>nextStage.Symbols.GetValueOrDefault(b.ObjectSlot.Key)==0))
                {
                    ulong ownerSeed=plan.OrderedRequests.OfType<StageInitializedRequest>().FirstOrDefault()?.Initialization.OwnerSeed
                        ??context.Runtime?.Origin.OwnerSeed??0UL;
                    int[] perm=[1,2,3,4];
                    ulong seedState=ownerSeed^0x9E3779B97F4A7C15UL;
                    for(int idx=perm.Length-1;idx>0;idx--)
                    {
                        seedState+=0x9E3779B97F4A7C15UL;
                        ulong z=seedState;
                        z=(z^(z>>30))*0xBF58476D1CE4E5B9UL;
                        z=(z^(z>>27))*0x94D049BB133111EBUL;
                        z^=z>>31;
                        int swap=(int)(z%(ulong)(idx+1));
                        (perm[idx],perm[swap])=(perm[swap],perm[idx]);
                    }
                    for(int idx=0;idx<4;idx++)
                    {
                        var applied=RunSirocoSymbolStep(context,nextStage,mechanics,runs,effects,initGates.Bindings[idx].ObjectSlot,perm[idx]);
                        nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                        if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)
                            return applied with {Effects=effects.ToImmutable()};
                    }
                }
                if(nextStage.Symbols.GetValueOrDefault(202)==1&&gates(context.Program) is {} revivalGates
                    &&(context.Kind==LocalRaidSharedRuntimeEventKind.Enter
                        ||context.Kind==LocalRaidSharedRuntimeEventKind.SourceSymbol&&context.SourceSymbol is {Key:>=203 and <=206,Value:1})
                    &&(context.ProposedRun??context.BeforeRun) is {} gateRun
                    &&revivalGates.Bindings.Any(b=>(uint)b.Dungeon.Value==gateRun.Prepared.Dungeon))
                {
                    var applied=RunSirocoSymbolStep(context,nextStage,mechanics,runs,effects,revivalGates.Revival,0);
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)
                        return applied with {Effects=effects.ToImmutable()};
                }
            }
            else if(nextStage.Scope.StageIndex==1&&context.Program.Symbols.Values.SingleOrDefault(s=>s.Key==230) is {Key:230} matchingSymbol)
            {
                int matching=
                    (nextStage.Symbols.GetValueOrDefault(240)==1&&nextStage.Symbols.TryGetValue(221,out int t1)&&nextStage.Symbols.TryGetValue(224,out int origin1)&&t1==origin1)
                    ||(nextStage.Symbols.GetValueOrDefault(241)==1&&nextStage.Symbols.TryGetValue(222,out int t2)&&nextStage.Symbols.TryGetValue(224,out int origin2)&&t2==origin2)
                    ||(nextStage.Symbols.GetValueOrDefault(242)==1&&nextStage.Symbols.TryGetValue(223,out int t3)&&nextStage.Symbols.TryGetValue(224,out int origin3)&&t3==origin3)
                    ?1:0;
                if(nextStage.Symbols.GetValueOrDefault(230)!=matching)
                {
                    var applied=RunSirocoSymbolStep(context,nextStage,mechanics,runs,effects,matchingSymbol,matching);
                    nextStage=applied.Stage;mechanics=applied.Mechanics;runs=applied.Runs;
                    if(applied.Phase==LocalRaidSharedRuntimePhase.Ended||nextStage.Cleared)
                        return applied with {Effects=effects.ToImmutable()};
                }
            }
        }
        return new(nextStage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,effects.ToImmutable());

        void Native(StageSymbol symbol,int before,int after,bool reassert)
        {
            var targets=ImmutableArray.CreateBuilder<LocalRaidSharedRunFence>();
            foreach(var run in runs.Values.Where(run=>run.Occupies).ToArray())
            {
                var old=run.Source??new(0,ImmutableDictionary<int,int>.Empty,[]);
                runs=runs.SetItem(run.PartyId,run with {Source=old with {Version=checked(old.Version+1),NativeSymbols=old.NativeSymbols.SetItem(symbol.Key,after)}});
                targets.Add(Fence(context,run));
            }
            // Reassert is retained even with zero delta, e.g. actual gate revival/reset source writes.
            effects.Add(new LocalRaidSharedNativeSymbolEffect(plan.Scope,context.EvidenceId,symbol,before,after,targets.ToImmutable(),reassert));
            if(plan.Scope is {RaidType:3,StageIndex:1}&&symbol.Key is 213 or 215 or 225&&after>0)
            {
                int Raw(string tag)
                {
                    var rows=context.Program.Special.PreyIsysDebuffRaw.Where(row=>row.Tag==tag).ToArray();
                    return rows.Length==1&&rows[0].Atoms is [{ } atom]&&atom is StageRawInteger {Value:>0} value
                        ?value.Value:throw Bad("Prey native debuff requires its exact positive one-value source fields");
                }
                // Native 013F7500 consumes these source symbols and applies raw30/raw180 to effect0x215.
                // The duration is milliseconds; no server-side HP percentage or second application is inferred.
                effects.Add(new LocalRaidSharedPreyDebuffEffect(plan.Scope,context.EvidenceId,symbol,Raw("VALUE OF PATTERN SUCCESS"),
                    Raw("VALUE OF CLEAR DEBUFF DUNGEON"),Raw("LIMIT TIME OF CLEAR DEBUFF DUNGEON"),
                    runs.Values.Where(run=>run.Occupies&&run.Prepared.Dungeon==LocalRaidModeRules.PreyBoss(context.Program.Mode)&&run.Room.MapId==LocalRaidModeRules.PreyBossMap(context.Program.Mode)).Select(run=>Fence(context,run)).ToImmutableArray()));
            }
        }
        void RetireRun(LocalRaidSharedRun run,StageKickPolicy policy)
        {
            runs=runs.SetItem(run.PartyId,run with {Phase=LocalDungeonPhase.Idle,Cleared=run.Cleared||policy==StageKickPolicy.Clear,PendingSirocoTerminal=null,
                Members=run.Members.Select(member=>member with {Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()});
            kicked.Add((run,policy));
            effects.Add(new LocalRaidSharedKickEffect(plan.Scope,context.EvidenceId,new(checked((int)run.Prepared.Dungeon)),policy,[Fence(context,run)]));
        }
        LocalRaidSharedSourceMaterialization End(LocalRaidSharedEndReason reason)
        {
            foreach(var run in runs.Values.Where(run=>run.Occupies).ToArray())RetireRun(run,StageKickPolicy.NoPenalty);
            effects.Add(new LocalRaidSharedEndedEffect(plan.Scope,context.EvidenceId,reason));
            long minimum=checked((context.Mechanics.SharedSource?.Version??-1)+1);
            source=source with {Version=Math.Max(source.Version,minimum),NextPhaseAtTick=null,StartAtTick=null};
            return new(nextStage,mechanics with {SharedSource=source},runs,LocalRaidSharedRuntimePhase.Ended,effects.ToImmutable());
        }
    }
    private static long? PartyDeathDeadline(LocalRaidSharedRun run,StageProgram program,byte phase,long frequency)
    {
        if(!run.Occupies||run.Cleared||run.RevivalBudget is {Pending:>0})return null;
        long? last=null;
        foreach(var member in run.Members)
        {
            if(member.Life==LocalRaidSharedMemberLife.Exited)continue;
            if(member.Life!=LocalRaidSharedMemberLife.Dead||member.DeathAtTick is not {} died)return null;
            last=Math.Max(last??died,died);
        }
        return checked(last+DeathReturnDelay(program,phase,frequency));
    }
    private LocalRaidSharedSourceMaterialization RunLifecycle(LocalRaidSharedPlanningContext context,StageExecutionState stage,
        LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,LocalRaidSharedRun previous,StageDungeonEventKind kind)
    {
        var step=context with {Kind=LocalRaidSharedRuntimeEventKind.Return,Stage=stage,Mechanics=mechanics,
            Runtime=context.Runtime is null?null:context.Runtime with {Stage=stage,Mechanics=mechanics,Runs=runs},BeforeRun=previous,
            ProposedRun=runs[previous.PartyId],EvidenceId=Guid.NewGuid(),SourceSymbol=null};
        StageOwnerFact fact;
        if(context.Program.RaidType==2&&!stage.Dungeons.ContainsKey(new(checked((int)previous.Prepared.Dungeon))))
        {
            var fwArea=mechanics.FiendwarDomain is {} fwDom
                ?FiendwarDomainPlanner.ResolveRunArea(context.Program,fwDom,previous)
                :FiendwarDomainPlanner.FindAreaByDungeon(context.Program,previous.Prepared.Dungeon);
            if(fwArea is null)
                return new(stage,mechanics,runs,LocalRaidSharedRuntimePhase.Running,[]);
            fact=new StageOwnerAreaEventFact(kind==StageDungeonEventKind.GaveUp?StageAreaEventKind.GaveUp:StageAreaEventKind.StateChanged,fwArea.Index);
        }
        else fact=new StageOwnerDungeonOccurrence(kind,new(checked((int)previous.Prepared.Dungeon)));
        var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
        var follow=new StageRuntimeKernel().Plan(context.Program,stage,new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,fact),dependencies);
        var applied=MaterializeCore(step,follow,planner.Materialize(follow,dependencies),recordReturnCooldown:false);
        return applied with {Effects=applied.Effects.Insert(0,new LocalRaidSharedVmStepEffect(follow.Scope,step.EvidenceId,FreezeForPublication(follow)))};
    }
    private LocalRaidSharedSourceMaterialization RunSirocoSymbolStep(LocalRaidSharedPlanningContext context,
        StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs,
        ImmutableArray<LocalRaidSharedSourceEffect>.Builder effects,StageSymbol symbol,int value)
    {
        var currentRuntime=context.Runtime is null?null:context.Runtime with {Stage=stage,Mechanics=mechanics,Runs=runs};
        var step=context with {Kind=LocalRaidSharedRuntimeEventKind.SourceSymbol,Stage=stage,Mechanics=mechanics,Runtime=currentRuntime,
            BeforeRun=null,ProposedRun=null,EvidenceId=Guid.NewGuid(),SourceSymbol=null};
        var planner=CreatePlanner(step);var dependencies=Dependencies(context.Program,planner,context.TimestampFrequency);
        var follow=new StageRuntimeKernel().Plan(context.Program,stage,
            new(stage.Scope,stage.Version,context.Tick,step.EvidenceId,new StageOwnerSymbolValue(symbol,value)),dependencies);
        var applied=MaterializeCore(step,follow,planner.Materialize(follow,dependencies),recordReturnCooldown:false);
        effects.Add(new LocalRaidSharedVmStepEffect(follow.Scope,step.EvidenceId,FreezeForPublication(follow)));
        effects.AddRange(applied.Effects);
        return applied;
    }
    private bool HasPendingSirocoTerminalReady(LocalRaidSharedPlanningContext context,StageExecutionState nextStage,
        LocalRaidMechanicsSnapshot mechanics,ImmutableDictionary<Guid,LocalRaidSharedRun> runs)
    {
        if(nextStage.Cleared||nextStage.Scope is not {RaidType:6,StageIndex:1})return false;
        var mode=context.Program.Mode;
        bool ready=mode switch
        {
            LocalRaidMode.Normal=>LocalRaidRecruiting.NormalDamageCoversRemaining(nextStage,mechanics),
            LocalRaidMode.Guide=>nextStage.Symbols.TryGetValue(226,out int gHp)&&gHp is >0 and <=10000
                &&nextStage.Symbols.GetValueOrDefault(227)>=gHp,
            LocalRaidMode.Hard=>LocalRaidRecruiting.HardDamageCoversRemaining(nextStage,mechanics),
            _=>false
        };
        if(!ready)return false;
        var nextRuntime=context.Runtime is null?null:context.Runtime with {Stage=nextStage,Mechanics=mechanics,Runs=runs};
        foreach(var run in runs.Values.OrderBy(r=>r.PartyIndex))
        {
            if(run.PendingSirocoTerminal is not {} pending||run.Cleared||run.SourceQualifiedTerminal is not null||!run.Occupies)continue;
            if(!pending.MatchesWindow(mode,mechanics))continue;
            var reporter=run.Members.SingleOrDefault(m=>m.Identity==pending.Reporter);
            if(reporter is not {Life:LocalRaidSharedMemberLife.Ready}||reporter.PersonalScene is {Active:true})continue;
            var checkContext=context with {Kind=LocalRaidSharedRuntimeEventKind.SirocoTerminal,Stage=nextStage,Mechanics=mechanics,
                Runtime=nextRuntime,BeforeRun=run,ProposedRun=run,Member=pending.Reporter,SourceSymbol=null};
            try{_=QualifySirocoTerminal(checkContext,pending.Input);return true;}
            catch(InvalidDataException){continue;}
        }
        return false;
    }
    private static long DeathReturnDelay(StageProgram program,byte phase,long frequency)
    {
        if(program.RaidType is 0 or 1)
        {
            var legacyRows=program.Common.PreludeOpaque.Where(row=>row.Tag=="DIE IMPRISON TIME"||row.Tag=="REVIVAL TIME").ToArray();
            if(legacyRows.Length==0)return checked(10L*frequency);
        }
        string tag=program.RaidType is 2 or 3?"DIE IMPRISON TIME":"REVIVAL TIME";
        var rows=program.Common.PreludeOpaque.Where(row=>row.Tag==tag).ToArray();
        if(rows.Length!=1||rows[0].Atoms.Any(atom=>atom is not StageRawInteger {Value:>0}))throw Bad("Missing exact raid death-return source vector");
        var values=rows[0].Atoms.Cast<StageRawInteger>().Select(atom=>atom.Value).ToArray();int seconds;
        if(program.RaidType==3)
        {if(values.Length!=5||values.Distinct().Count()!=1)throw Bad("Prey death-imprison vector needs a proved index mapping before differing values can be used");seconds=values[0];}
        else if(program.RaidType==2)
        {if(values.Length!=5)throw Bad("Fiendwar death-imprison vector must declare 5 increasing durations");seconds=values[0];}
        else{if(values.Length!=program.Common.PhaseMax)throw Bad("Revival source must declare one delay for each phase");seconds=values[phase];}
        return checked((long)seconds*frequency);
    }
    private static LocalRaidSharedSourceSnapshot SourceSnapshot(LocalRaidSharedPlanningContext context)
    {
        if(context.Program.Common.PhaseTimeOverRaw.Length<=context.Stage.Scope.StageIndex||context.Program.Common.PhaseTimeOverRaw.Any(value=>value<=0)
            ||context.Program.Common.PhaseBreakTimeRaw<0||context.Program.Common.StartDelayTimeRaw<0)throw Bad("Invalid source phase/total time limits");
        long started=context.Runtime?.Origin.StartedAtTick??context.Tick;
        long? total=context.Program.Common.PhaseTotalTimeOverRaw is {} seconds?checked(started+(long)seconds*context.TimestampFrequency):null;
        return new(context.Stage.Scope,0,started,checked(started+(long)context.Program.Common.PhaseTimeOverRaw[context.Stage.Scope.StageIndex]*context.TimestampFrequency),
            total,null,null,ImmutableDictionary<Guid,ImmutableArray<OzmaDomainEffect>>.Empty)
            {StartAtTick=context.Stage.Scope.StageIndex==0?checked(started+(long)context.Program.Common.StartDelayTimeRaw*context.TimestampFrequency):null};
    }
    internal static bool HasPreyDebuffSource(StageProgram program)
        =>program.RaidType==3&&!program.Special.PreyIsysDebuffRaw.IsDefaultOrEmpty&&new[]{"VALUE OF PATTERN SUCCESS","VALUE OF CLEAR DEBUFF DUNGEON","LIMIT TIME OF CLEAR DEBUFF DUNGEON"}
            .All(tag=>program.Special.PreyIsysDebuffRaw.Count(row=>row.Tag==tag&&row.Atoms.Length==1&&row.Atoms[0] is StageRawInteger {Value:>0})==1);
    internal static long? ClearReturnDelay(StageProgram program,byte phase,uint dungeon,long frequency)
    {
        if(program.RaidType==2)
        {
            var stage=program.Stages.SingleOrDefault(s=>s.WireIndex==phase);
            if(stage is null)return null;
            if(stage.Dungeons.Any(d=>(uint)d.Id.Value==dungeon)||stage.Areas.Any(a=>(uint)a.DungeonId==dungeon))
                return checked(5L*frequency);
            return null;
        }
        var row=program.Stages.SingleOrDefault(stage=>stage.WireIndex==phase)?.Dungeons.SingleOrDefault(d=>(uint)d.Id.Value==dungeon);
        if(row is null)return null;
        if(row.ReturnVillageTimeRaw is >0 and int declared)return checked((long)declared*frequency);
        return (program.RaidType is 0 or 1 or 3)&&!(program.RaidType==3&&phase==1&&dungeon==5003)?checked(5L*frequency):null;
    }
    public static string? RetryCooldownKey(StageDungeonDefinition declaration,ushort uid)
        =>declaration.MemberRetryTimeRaw is >0
            ?(declaration.RetryTimeGroupRaw is >0 and int group?$"{uid}:g:{group}":$"{uid}:d:{declaration.Id.Value}"):null;
    internal static LocalRaidSharedSourceSnapshot RecordRetryCooldown(StageProgram program,byte phase,uint dungeon,
        IEnumerable<ushort> members,long tick,long frequency,LocalRaidSharedSourceSnapshot source)
    {
        var row=program.Stages.SingleOrDefault(stage=>stage.WireIndex==phase)?.Dungeons.SingleOrDefault(d=>(uint)d.Id.Value==dungeon);
        if(row?.MemberRetryTimeRaw is not (>0 and int seconds))return source;
        long until=checked(tick+(long)seconds*frequency);
        var map=source.MemberRetryUntilTicks;
        foreach(ushort uid in members)
        {
            string key=RetryCooldownKey(row,uid)!;
            if(!map.TryGetValue(key,out long prior)||until>prior)map=map.SetItem(key,until);
        }
        return ReferenceEquals(map,source.MemberRetryUntilTicks)?source:source with {MemberRetryUntilTicks=map};
    }
}
