using System.Collections.Immutable;

namespace Serve100.Game;

// These immutable calculation snapshots belong to the existing raid owner;
// they are neither an online roster nor a separate state owner.
public sealed record LocalRaidMechanicsSnapshot(StageExecutionScope Scope,
    ImmutableArray<ushort> Members,PreyShipSnapshot? Ship=null,OzmaSanitySnapshot? Sanity=null)
{
    public SirocoBossFormSnapshot? SirocoForms {get;init;}
    public SirocoSharedHpSnapshot? SirocoSharedHp {get;init;}
    public PreyAreaSpawnSnapshot? PreyAreas {get;init;}
    public PreyAreaPresence? PreyPresence {get;init;}
    public LocalRaidSharedSourceSnapshot? SharedSource {get;init;}
    public AntonDomainSnapshot? AntonDomain {get;init;}
    public LukeDomainSnapshot? LukeDomain {get;init;}
    public FiendwarDomainSnapshot? FiendwarDomain {get;init;}
}
public sealed record LocalRaidShipEffect(StageExecutionScope Scope,long StageVersion,string BindingIdentity,
    PreyShipSnapshot Before,PreyShipPlan Plan) : StageRuntimeDomainRequest;
public sealed record LocalRaidSanityEffect(StageExecutionScope Scope,long StageVersion,string BindingIdentity,
    OzmaSanitySnapshot Before,OzmaSanityPlan Plan) : StageRuntimeDomainRequest;

public sealed record LocalRaidSirocoFormEffect(StageExecutionScope Scope,long StageVersion,string BindingIdentity,
    SirocoBossFormSnapshot Before,SirocoBossFormPlan Plan) : StageRuntimeDomainRequest;

/// <summary>Pure calculated effects for ship, sanity and Siroco form choices.
/// Admission, spawn, combat, rewards and the remaining mechanics have separate
/// real consumers; this partial registry cannot mark a full raid ready.</summary>
public sealed partial class LocalRaidMechanicsPlanner : IStageRuntimeDomainPlanner
{
    private readonly LocalRaidSirocoOccupancy? occupancy;
    private readonly StageProgram program;
    private readonly LocalRaidVmSymbolBindings vmSymbols;
    private readonly StageExecutionState stage;
    private readonly LocalRaidMechanicsSnapshot before;
    private readonly Guid evidence;
    private readonly long unixSeconds;
    private readonly long timestampFrequency;
    private readonly PreyShipDefinition? shipDefinition;
    private readonly PreyShipPolicy? shipPolicy;
    private readonly OzmaSanityDefinition? sanityDefinition;
    private readonly OzmaSanityPolicy? sanityPolicy;
    private readonly SirocoBossFormSourceBindings? sirocoBindings;
    private readonly SirocoBossFormPolicy? sirocoPolicy;
    public string Identity {get;}
    public Guid EvidenceId=>evidence;
    private const int OzmaAltarSeconds=180;
    private bool NormalOzmaPhaseOne=>program is {RaidType:7,Mode:LocalRaidMode.Normal}
        &&stage.Scope.StageIndex==0;

    public long ScheduleDelayTicks(StageAction action,long declaredTicks)
    {
        if(!NormalOzmaPhaseOne)return declaredTicks;
        // 赤红乐园祭坛重新开放也会恢复卡赞不死。实际复开、面板计时和解除不死必须共用截止时间。
        const int altar=100000598;
        int seconds=action switch
        {
            StageReserveDungeonState {Dungeon.Value:altar,State:StageDungeonState.Open,DelayRaw:90}=>OzmaAltarSeconds,
            StageSetTimer {Key:{Family:StageTimerFamily.Ordinary,RawB:altar,RawA:1},DurationRaw:90}=>OzmaAltarSeconds,
            StageSetTimer {Key:{Family:StageTimerFamily.Ordinary,RawB:altar,RawA:3},DurationRaw:30}=>OzmaAltarSeconds,
            StageSetTimer {Key:{Family:StageTimerFamily.Ordinary,RawB:altar,RawA:4},DurationRaw:35}=>OzmaAltarSeconds+5,
            _=>0
        };
        return seconds==0?declaredTicks:checked(seconds*timestampFrequency);
    }


    public LocalRaidMechanicsPlanner(StageProgram program,StageExecutionState stage,LocalRaidMechanicsSnapshot before,
        Guid evidence,long timestampFrequency,long unixSeconds)
        :this(program,stage,before,evidence,timestampFrequency,unixSeconds,null) { }
    public LocalRaidMechanicsPlanner(StageProgram program,StageExecutionState stage,LocalRaidMechanicsSnapshot before,
        Guid evidence,long timestampFrequency,long unixSeconds,SirocoBossFormSourceBindings? formBindings)
        :this(program,stage,before,evidence,timestampFrequency,unixSeconds,formBindings,null) { }
    public LocalRaidMechanicsPlanner(StageProgram program,StageExecutionState stage,LocalRaidMechanicsSnapshot before,
        Guid evidence,long timestampFrequency,long unixSeconds,SirocoBossFormSourceBindings? formBindings,LocalRaidSirocoOccupancy? occupancy)
        :this(program,stage,before,evidence,timestampFrequency,unixSeconds,formBindings,occupancy,null) { }
    private LocalRaidMechanicsPlanner(StageProgram program,StageExecutionState stage,LocalRaidMechanicsSnapshot before,
        Guid evidence,long timestampFrequency,long unixSeconds,SirocoBossFormSourceBindings? formBindings,LocalRaidSirocoOccupancy? occupancy,
        LocalRaidSharedPlannerBinding? sharedBinding)
    {
        sharedContext=sharedBinding?.Context;sharedGates=sharedBinding?.Gates;sharedOzmaNative=sharedBinding?.OzmaNative;
        if(sharedBinding is not null&&program.RaidType==7)sharedOzma=OzmaDomainDefinition.Freeze(program);
        if(sharedBinding is not null&&program.RaidType==6&&formBindings is not null)sharedFutureHp=SirocoSharedHpDefinition.Freeze(program,formBindings);
        this.occupancy=occupancy;occupancy?.ValidateBinding(program,stage,before.Members);
        this.program=program;this.stage=stage;this.before=before;this.evidence=evidence;this.unixSeconds=unixSeconds;
        this.timestampFrequency=timestampFrequency;
        vmSymbols=LocalRaidVmSymbolBindings.Freeze(program);
        if(before.Scope!=stage.Scope||stage.Scope.RaidType!=program.RaidType
            ||stage.Scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(program)||evidence==Guid.Empty
            ||before.Members.IsDefaultOrEmpty||before.Members.Length>program.Common.RaidMemberMax
            ||before.Members.Any(uid=>uid is 0 or ushort.MaxValue)||before.Members.Distinct().Count()!=before.Members.Length
            ||before.Ship is {} ship&&(program.RaidType!=3||ship.Scope!=stage.Scope)
            ||before.Sanity is {} sanity&&(program.RaidType!=7||sanity.Scope!=stage.Scope||!sanity.Roster.SequenceEqual(before.Members))
            ||before.PreyAreas is {} areas&&(program.RaidType!=3||areas.Scope!=stage.Scope||!areas.Members.SequenceEqual(before.Members)))
            throw Invalid("Mechanics require their exact stage source, scope and complete supplied real roster.");
        if(before.Ship is not null){shipDefinition=PreyShipDefinition.Freeze(program);shipPolicy=PreyShipPolicy.LocalPerSecondRingV1(timestampFrequency);}
        if(before.Sanity is not null){sanityDefinition=OzmaSanityDefinition.Freeze(program);sanityPolicy=OzmaSanityPolicy.LocalSeconds(timestampFrequency);}
        if(before.PreyAreas is {} areaSnapshot)
        {
            preyAreaDefinition=PreyAreaSpawnDefinition.Freeze(program,PreyDungeonTypeBindings.Freeze(program));
            preyAreaPolicy=PreyAreaSpawnPolicy.LocalV1(timestampFrequency,0);
            if(before.PreyPresence is not {} presence)throw Invalid("Areas require an explicit observed presence witness.");
            try{PreyAreaSpawnEngine.ValidatePresenceBinding(preyAreaDefinition,areaSnapshot,preyAreaPolicy,presence);}
            catch(PreyAreaSpawnException error){throw Invalid(error.Message);}
        }
        else if(before.PreyPresence is not null)throw Invalid("A Prey presence witness requires its area snapshot.");
        if(formBindings is not null)
        {
            if(program.RaidType!=6||formBindings.SourceIdentity!=stage.Scope.SourceIdentity)
                throw Invalid("Siroco form bindings belong to another prepared ordinary source.");
            sirocoBindings=formBindings;sirocoPolicy=SirocoBossFormPolicy.ForMode(program.Mode);
        }
        if(before.SirocoForms is {} forms&&(sirocoBindings is null||forms.Scope!=stage.Scope||stage.Scope.StageIndex!=1
            ||forms.BindingsIdentity!=sirocoBindings.Identity||forms.PolicyIdentity!=sirocoPolicy!.Identity))
            throw Invalid("Siroco form snapshot lacks its exact stage2 bindings and policy.");
        (sharedHpDefinition,sharedHpPolicy)=PrepareSharedHpDefinition();
        Identity=OzmaSanityIdentity.Hash(w=>
        {
            if(occupancy is null)w.Write("local-raid-mechanics-bindings/v6-siroco-shared-prefix");
            else {w.Write("local-raid-mechanics-bindings/v7-siroco-occupancy");w.Write(occupancy.Definition.Identity);w.Write(LocalRaidSirocoOccupancyDefinition.Policy);}
            w.Write(stage.Scope.SourceIdentity);w.Write(vmSymbols.Identity);
            if(NormalOzmaPhaseOne){w.Write("ozma-normal-altar/v2");w.Write(OzmaAltarSeconds);}
            w.Write(shipDefinition?.Identity??"");w.Write(shipPolicy?.Identity??"");
            w.Write(sanityDefinition?.Identity??"");w.Write(sanityPolicy?.Identity??"");
            w.Write(sirocoBindings?.Identity??"");w.Write(sirocoPolicy?.Identity??"");
            w.Write(before.PreyAreas?.DefinitionIdentity??"");w.Write(before.PreyAreas?.PolicyIdentity??"");
            w.Write(preyAreaDefinition is null?"":"explicit-prey-presence-witness/v1");
            w.Write(sharedHpDefinition?.Identity??"");w.Write(sharedHpPolicy?.Identity??"");
            if(sharedBinding is not null){w.Write("SharedSourceVmAndNativeScriptV1");w.Write(sharedGates?.Identity??"");
                w.Write(sharedOzma?.Identity??"");w.Write(sharedFutureHp?.Identity??"");}
            if(sharedOzmaNative is not null){w.Write(LocalRaidSharedOzmaNativeBindings.Policy);w.Write(sharedOzmaNative.Identity);}
        });
        ValidateSharedHpSnapshot(before.SirocoSharedHp,stage.Symbols,stage.ClockTick);
    }
    private static StageRuntimeException Invalid(string message)=>new("InvalidDomainPlan",message);
    private bool Frozen(StageAction action)=>program.Stages.Single(s=>s.WireIndex==stage.Scope.StageIndex)
        .Rules.SelectMany(r=>r.OrderedActions).Contains(action);
    private bool Declared(StageAction action)=>program.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.OrderedActions).Contains(action);
    public bool CoversMechanic(StageMechanic mechanic)=>SharedCoversMechanic(mechanic)??(mechanic switch
    {StageMechanic.PreySlenikon=>shipDefinition is not null,
        StageMechanic.PreySpawn=>preyAreaDefinition is not null,
        StageMechanic.ScriptSymbolEffects=>AllRegularWritesCovered(),
        StageMechanic.OzmaSanity=>sanityDefinition is not null,
        StageMechanic.SirocoBossType=>sirocoBindings is not null,
        StageMechanic.SirocoSharedHp=>sharedHpDefinition is not null&&before.SirocoSharedHp is not null,_=>false});
    public bool CanPlan(StageAction action)=>Declared(action)&&(SharedCanPlan(action)||preyAreaDefinition?.CanPlan(action)==true||vmSymbols.CanPlan(action)||action is StagePreySlenikon&&shipDefinition is not null
        ||action is StageSetSymbol {Target.Key:206,Target.Name:"SLENIKON INVINCIBILITY"}&&shipDefinition is not null
        ||OzmaSanityDefinition.IsSanity(action)&&sanityDefinition is not null
        ||action is StageSirocoSetBossType or StageSirocoChangeBossType&&sirocoBindings?.Actions.Contains(action)==true
        ||before.SirocoSharedHp is not null&&sharedHpDefinition?.CanPlan(action)==true);
    private bool AllRegularWritesCovered()
    {
        var writes=program.Stages.SelectMany(s=>s.Rules).SelectMany(r=>r.OrderedActions)
            .Where(a=>a is StageSetSymbol or StageAssignSymbol or StageSubtractSymbol).ToArray();
        return writes.Length>0&&writes.All(CanPlan);
    }
    public bool SupportsDungeonTypeCounts=>occupancy is not null||sharedContext is not null;
    // Called by the existing owner after fresh lease/stock reads and only for
    // a fresh non-replay publication. This does not manufacture an empty set.
    public void RevalidateOccupancy(CommandContext context,StageProgram source,CancellationToken token=default)
    {token.ThrowIfCancellationRequested();occupancy?.Revalidate(context,source,token);}
    public int DungeonTypeInCount(StageDomainPlanningContext context,string type,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(sharedContext is not null)return SharedDungeonTypeCount(context,type,token);
        if(occupancy is null)throw Invalid("No original-context occupancy capsule is registered.");
        _=Fold(context.PlannedDomainRequests,token,sharedTick:context.ClockTick);
        return occupancy.Count(program,stage,context,type,token);
    }

    private LocalRaidMechanicsSnapshot Fold(IEnumerable<StageRuntimeDomainRequest> requests,CancellationToken token,bool replayPrey=false,long? sharedTick=null)
    {
        var next=before;int ordinal=0;var expectedPrey=new Queue<StageRuntimeDomainRequest>();bool previousPrey=false;bool allowDomainValues=false;
        foreach(var request in requests)
        {
            token.ThrowIfCancellationRequested();
            bool consumedPrey=false;bool consumedDomain=false;
            if(expectedPrey.Count>0)
            {
                if(!Equals(expectedPrey.Dequeue(),request))throw Invalid("Prey calculated value sequence differs from its exact preceding effect.");
                consumedPrey=true;
            }
            else if(allowDomainValues&&request is StageDomainSymbolValueRequest or StageDomainDungeonStateValueRequest)
                consumedDomain=true;
            else if(previousPrey&&request is StageDomainSymbolValueRequest or StageDomainDungeonStateValueRequest)
                throw Invalid("Unexpected extra Prey calculated value.");
            if(request is not (StageDomainSymbolValueRequest or StageDomainDungeonStateValueRequest))
            {
                previousPrey=request is LocalRaidPreyAreaEffect;
                allowDomainValues=request is LocalRaidAntonHatcheryRequest or LocalRaidLukeActionRequest or LocalRaidFiendwarActionRequest;
            }
            switch(request)
            {
                case LocalRaidSharedScriptEffect or LocalRaidSharedKickRequest or LocalRaidSharedOzmaRequest or LocalRaidAntonHatcheryRequest or LocalRaidLukeActionRequest or LocalRaidFiendwarActionRequest:
                    next=FoldShared(next,request,ordinal,token);break;
                case LocalRaidSirocoSharedHpEffect effect:
                    next=FoldSharedHp(next,effect,ordinal,sharedTick,token);break;
                case LocalRaidPreyAreaEffect effect:
                    next=FoldPrey(next,effect,ordinal,replayPrey,token);
                    foreach(var value in PreyValues(effect.Input.Context,effect.Plan))expectedPrey.Enqueue(value);
                    break;
                case StageDomainDungeonStateValueRequest state:
                    if((!consumedPrey&&!consumedDomain)||state.BindingIdentity!=Identity||!program.Stages.Single(s=>s.WireIndex==stage.Scope.StageIndex).Dungeons.Any(d=>d.Id==state.Dungeon)||!Enum.IsDefined(state.Before)||!Enum.IsDefined(state.After))
                        throw Invalid("Calculated state prefix lacks its exact preceding domain producer/dungeon/binding.");
                    break;
                case StageStorageOnlySymbolRequest storage:
                    if(storage.Symbol.Key is >=317 and <=320)ValidateFixedPreyStorage(next,storage);
                    else if(storage.BindingIdentity!=Identity||!vmSymbols.CanStore(stage.Scope.StageIndex,storage.Symbol))
                        throw Invalid("Storage-only effect belongs to another registry or approved phase symbol.");
                    break;
                case LocalRaidShipEffect effect:
                    if(effect.Scope!=stage.Scope||effect.StageVersion!=stage.Version||effect.BindingIdentity!=Identity
                        ||effect.Before!=next.Ship||effect.Plan.After.Scope!=stage.Scope
                        ||effect.Plan.After.DefinitionIdentity!=shipDefinition?.Identity||effect.Plan.After.PolicyIdentity!=shipPolicy?.Identity)
                        throw Invalid("Ship effect no longer follows this same stage and immutable domain prefix.");
                    next=next with {Ship=effect.Plan.After};break;
                case LocalRaidSanityEffect effect:
                    if(effect.Scope!=stage.Scope||effect.StageVersion!=stage.Version||effect.BindingIdentity!=Identity
                        ||effect.Before!=next.Sanity||effect.Plan.After.Scope!=stage.Scope||effect.Plan.Scope!=stage.Scope
                        ||effect.Plan.ExpectedVersion!=effect.Before.Version
                        ||effect.Plan.After.DefinitionIdentity!=sanityDefinition?.Identity||effect.Plan.After.PolicyIdentity!=sanityPolicy?.Identity
                        ||!effect.Plan.After.Roster.SequenceEqual(before.Members))
                        throw Invalid("Sanity effect no longer follows this same stage and immutable domain prefix.");
                    next=next with {Sanity=effect.Plan.After};break;
                case LocalRaidSirocoFormEffect effect:
                    if(effect.Scope!=stage.Scope||effect.StageVersion!=stage.Version||effect.BindingIdentity!=Identity
                        ||effect.Before!=next.SirocoForms||effect.Plan.Scope!=stage.Scope||effect.Plan.After.Scope!=stage.Scope
                        ||effect.Plan.ExpectedVersion!=effect.Before.Version||effect.Plan.After.OwnerSeed!=effect.Before.OwnerSeed
                        ||effect.Plan.After.BindingsIdentity!=sirocoBindings?.Identity||effect.Plan.After.PolicyIdentity!=sirocoPolicy?.Identity)
                        throw Invalid("Siroco form effect does not follow the current immutable stage prefix.");
                    next=next with {SirocoForms=effect.Plan.After};break;
                case StageDomainSymbolValueRequest value:
                    if(value.BindingIdentity!=Identity||!program.Symbols.TryGetValue(value.Symbol.Name,out var known)||known!=value.Symbol)
                        throw Invalid("Calculated symbol prefix belongs to another canonical binding.");
                    break;
                default:throw Invalid("This registry cannot materialize another domain's effect.");
            }
            ordinal++;
        }
        if(expectedPrey.Count!=0)throw Invalid("Prey calculated values are missing after their effect.");
        return next;
    }
    public LocalRaidMechanicsSnapshot Materialize(StageExecutionPlan plan,StageRuntimeDependencies dependencies,CancellationToken token=default)
    {
        try{return MaterializeCore(plan,dependencies,token);}
        catch(Exception error)when(sharedContext is not null&&SharedDomainFault(error)){throw Invalid(error.Message);}
    }
    private LocalRaidMechanicsSnapshot MaterializeCore(StageExecutionPlan plan,StageRuntimeDependencies dependencies,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(dependencies.Domain,this)||plan.EvidenceId!=evidence)throw Invalid("Mechanics plan belongs to another current registry/evidence input.");
        StageRuntimeKernel.EnsureApplicable(plan,stage,dependencies);
        ValidateSharedTrace(plan);
        if(plan.IgnoredAfterClear)
        {
            if(!stage.Cleared||!ReferenceEquals(plan.After,stage)||!plan.OrderedRequests.IsEmpty||!plan.Actions.IsEmpty)
                throw Invalid("A cleared-stage observation cannot manufacture effects or another VM snapshot");
            return before;
        }
        var initial=plan.OrderedRequests.OfType<StageInitializedRequest>().ToArray();
        if(initial.Length>0)
        {
            if(initial.Length!=1||!ReferenceEquals(plan.OrderedRequests[0],initial[0]))
                throw Invalid("Initialization must be the unique first request before domain materialization.");
            var image=initial[0].Initialization;
            try{LocalRaidInitialization.ValidateImage(image);}
            catch(InvalidDataException error){throw Invalid(error.Message);}
            if(initial[0].DomainIdentity!=Identity||image.Mechanics!=before||image.Scope!=stage.Scope||image.Source!=program.Source
                ||image.EvidenceId!=evidence||image.ClockTick!=plan.After.ClockTick||image.TimestampFrequency!=timestampFrequency
                ||image.ActivatedAtUtc.ToUnixTimeSeconds()!=unixSeconds)
                throw Invalid("Initialization image does not match this exact complete materializer snapshot and clock.");
        }
        ValidateSharedHpTrace(plan,token);
        ValidateSharedHpFrames(plan,token);
        var result=Fold(plan.OrderedRequests.OfType<StageRuntimeDomainRequest>(),token,replayPrey:true,sharedTick:plan.After.ClockTick);
        ValidateSharedHpSnapshot(result.SirocoSharedHp,plan.After.Symbols,plan.After.ClockTick);
        return result;
    }
}
