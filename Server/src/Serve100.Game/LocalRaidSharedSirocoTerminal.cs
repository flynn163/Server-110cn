using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalRaidSharedSirocoTerminalInput(LocalRaidSharedRunFence Fence,uint NativeIdentity,
    LocalRaidSharedDeathReport Report,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedPendingSirocoTerminal(LocalRaidSharedRunFence Fence,
    LocalPlayerIdentity Reporter,LocalRaidSharedSirocoTerminalInput Input,long? GuideFormVersion=null,long? GuideDamageGeneration=null)
{
    internal bool MatchesWindow(LocalRaidMode mode,LocalRaidMechanicsSnapshot mechanics)=>mode!=LocalRaidMode.Guide
        ||GuideFormVersion is {} version&&mechanics.SirocoForms?.Version==version
            &&GuideDamageGeneration is {} generation&&mechanics.SirocoSharedHp?.Streams.GetValueOrDefault(227)?.ResetGeneration==generation;
}
public interface ILocalRaidSharedSirocoTerminalServices
{
    LocalRaidSharedSirocoTerminalWitness QualifySirocoTerminal(LocalRaidSharedPlanningContext context,LocalRaidSharedSirocoTerminalInput input);
    void PreQualifyPendingSirocoTerminal(LocalRaidSharedPlanningContext context,LocalRaidSharedSirocoTerminalInput input)
        =>QualifySirocoTerminal(context,input);
}

/// <summary>A source-qualified client terminal, not a server-observed dynamic actor birth or independent HP verification.</summary>
public sealed class LocalRaidSharedSirocoTerminalWitness
{
    public const string Policy="TrustedSharedSirocoTerminalV1";
    public string PolicyIdentity {get;}
    public string Qualification=>"source-qualified client terminal";
    public LocalRaidSharedRunFence Fence {get;}
    public LocalRaidSharedAdmissionIdentity Reporter {get;}
    public long StageVersion {get;}
    public uint NativeIdentity {get;}
    public LocalRaidSharedDeathReport Report {get;}
    public string BodySha256 {get;}
    public string BindingsIdentity {get;}
    public ushort SourceControllerActor {get;}
    public StageSymbol TypeSymbol {get;}
    public SirocoBossFormSourceBinding SourceSelectedForm {get;}
    public SirocoBossResourceEvidence ProcSource {get;}
    internal LocalRaidSharedSirocoTerminalWitness(LocalRaidSharedPlanningContext context,LocalRaidSharedSirocoTerminalInput input,
        SirocoBossFormSourceBindings bindings,ushort controller,StageSymbol type,SirocoBossFormSourceBinding form)
    {
        PolicyIdentity=bindings.Mode switch
        {
            LocalRaidMode.Normal=>Policy,
            LocalRaidMode.Guide=>"SourceBoundSirocoGuideControllerTerminalV1",
            _=>"SourceDeclaredSirocoModeTerminalV1"
        };
        Fence=input.Fence;Reporter=LocalRaidSharedAdmissionRules.Identity(context.Member!);StageVersion=context.Stage.Version;
        NativeIdentity=input.NativeIdentity;Report=input.Report;BodySha256=Convert.ToHexString(SHA256.HashData(input.Report.CompleteBody.AsSpan()));
        BindingsIdentity=bindings.Identity;SourceControllerActor=controller;TypeSymbol=type;SourceSelectedForm=form;ProcSource=bindings.ProcSource;
    }
}

public sealed partial class LocalRaidSharedSourceServices:ILocalRaidSharedSirocoTerminalServices
{
    public LocalRaidSharedSirocoTerminalWitness QualifySirocoTerminal(LocalRaidSharedPlanningContext context,LocalRaidSharedSirocoTerminalInput input)
        =>QualifySirocoTerminalCore(context,input,allowAboveLowerBound:false);
    public void PreQualifyPendingSirocoTerminal(LocalRaidSharedPlanningContext context,LocalRaidSharedSirocoTerminalInput input)
        =>_=QualifySirocoTerminalCore(context,input,allowAboveLowerBound:true);
    private LocalRaidSharedSirocoTerminalWitness QualifySirocoTerminalCore(LocalRaidSharedPlanningContext context,
        LocalRaidSharedSirocoTerminalInput input,bool allowAboveLowerBound)
    {
        if(input.Report is null)throw Bad("Source terminal omitted its complete actual C39 report");
        var run=context.BeforeRun??throw Bad("Source terminal requires its actual loaded run");Reporter(context,run);
        var binding=forms(context.Program)??throw Bad("Source terminal requires the exact prepared Siroco source forms");
        if(context.Stage.Scope is not {RaidType:6,StageIndex:1}||run.Prepared.Mode!=context.Program.Mode||binding.Mode!=context.Program.Mode
            ||!LocalRaidSirocoModeSource.IsFinal(context.Program.Mode,run.Prepared.Dungeon)
            ||binding.SourceIdentity!=context.Stage.Scope.SourceIdentity||input.Fence!=Fence(context,run)
            ||!context.Stage.Symbols.TryGetValue(226,out int hp)
            ||(context.Program.Mode switch
            {
                LocalRaidMode.Normal=>hp is <1 or >10000
                    ||!allowAboveLowerBound&&!LocalRaidRecruiting.NormalDamageCoversRemaining(context.Stage,context.Mechanics),
                LocalRaidMode.Guide=>hp is <1 or >10000,
                LocalRaidMode.Hard=>hp>10000||(allowAboveLowerBound&&hp<1&&context.Mechanics.SirocoSharedHp is not {Version:>1}),
                _=>true
            }))
            throw Bad("Source terminal needs its exact current mode, initialized source aggregate and form scope");
        // Guide and Hard source ON_CLEAR set the phase aggregate to zero.
        if(context.Program.Mode!=LocalRaidMode.Normal&&!context.Program.Stages.Single(s=>s.WireIndex==1).Rules.Any(rule=>
            rule.EventFilter is StageDungeonEvent {Kind:StageDungeonEventKind.Cleared} clear&&(uint)clear.Dungeon.Value==run.Prepared.Dungeon
            &&rule.OrderedActions.Any(a=>a is StageSetSymbol {Target.Key:226,Operation:StageSetOperation.AssignConstant,Operand:StageConstantOperand {Value:0}})))
            throw Bad("This mode has no source terminal-zero rule for the actual final dungeon");
        var slot=binding.Slots.SingleOrDefault(value=>(uint)value.Dungeon.Value==run.Prepared.Dungeon)??throw Bad("No actual source form slot");
        var assigned=context.Mechanics.SirocoForms;
        if(assigned is null||assigned.Scope!=context.Stage.Scope||assigned.BindingsIdentity!=binding.Identity
            ||!context.Stage.Symbols.TryGetValue(slot.TypeSymbol.Key,out int current)||!assigned.SymbolValues.TryGetValue(slot.TypeSymbol.Key,out int chosen)||current!=chosen)
            throw Bad("Source terminal lacks the actual current VM form assignment");
        var form=binding.Forms.SingleOrDefault(value=>value.TypeValue==current)??throw Bad("Current source-selected form is not in the frozen three-form set");
        uint map=LocalRaidSirocoModeSource.BossMap(context.Program.Mode,run.Prepared.Dungeon);
        if(run.Room.MapId!=map||run.Room.X!=run.Prepared.Layout.BossX||run.Room.Y!=run.Prepared.Layout.BossY)
            throw Bad("Source terminal is outside this actual prepared boss scene");
        var controller=SharedSirocoController(run);
        var bytes=input.Report.CompleteBody;
        if(bytes.IsDefault||bytes.Length<74||bytes.Length!=74+14*bytes[30]
            ||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan())!=input.NativeIdentity
            ||System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan().Slice(4))!=input.Report.Owner)
            throw Bad("Source-qualified terminal requires the complete exact native C39 body and original uint identity");
        if(context.Program.Mode==LocalRaidMode.Guide&&input.NativeIdentity!=controller.Actor)
            throw Bad("Siroco death is not the current source controller");
        if(context.Program.Mode==LocalRaidMode.Guide)
        {
            var damage=context.Program.Special.SharedHp.Single(value=>value.Dungeon==slot.Dungeon).DamageSymbol;
            var progress=context.Mechanics.SirocoSharedHp;
            if(progress is null||progress.Scope!=context.Stage.Scope||progress.Values.GetValueOrDefault(226)!=hp
                ||!progress.Streams.TryGetValue(damage.Key,out var stream))throw Bad("Missing current Guide Siroco damage window");
            // An early controller removal is only one of the two required observations.
            // Keep the original report, form version and reset generation until this window's damage arrives.
            if(!allowAboveLowerBound&&(stream.Run is not {Active:true,NativeController:{} origin} observed||stream.LastSequence<=0
                ||observed.PartyId!=run.PartyId||observed.RunId!=run.RunId||observed.RunVersion!=run.RoomGeneration
                ||observed.Reporter!=context.Member!.Uid||observed.Dungeon!=slot.Dungeon||observed.FormBindingsIdentity!=binding.Identity
                ||observed.FormType!=form.TypeValue||origin.ActorKey!=controller.Actor||origin.ControllerCode!=controller.Monster.Code
                ||origin.DungeonSourceHash!=run.Prepared.SourceHash||origin.LayoutHash!=run.Prepared.Layout.ResourceHash
                ||origin.ProcSource!=binding.ProcSource||origin.ExpectedForm.MonsterSource!=form.MonsterSource
                ||origin.ExpectedForm.MonsterIndex!=form.MonsterIndex||origin.ExpectedForm.TypeValue!=form.TypeValue
                ||!context.Stage.Symbols.TryGetValue(damage.Key,out int offset)||offset!=stream.LastOffset||offset!=progress.Values.GetValueOrDefault(damage.Key)
                ||offset<hp))
                throw Bad("Guide Siroco controller requires the current form's full remaining shared HP offset in this room");
        }
        else if(context.Program.Mode==LocalRaidMode.Hard||context.Program.Mode==LocalRaidMode.Normal&&hp>1&&!allowAboveLowerBound)
        {
            var damage=context.Program.Special.SharedHp.Single(value=>value.Dungeon==slot.Dungeon).DamageSymbol;
            var progress=context.Mechanics.SirocoSharedHp;
            if(progress is null||progress.Scope!=context.Stage.Scope||progress.Values.GetValueOrDefault(226)!=hp
                ||!progress.Streams.TryGetValue(damage.Key,out var stream))
                throw Bad("Missing current Siroco damage window");
            if(!allowAboveLowerBound)
            {
                if(stream.Run is {Active:true,NativeController:{} origin} observed
                    &&(observed.PartyId!=run.PartyId||observed.RunId!=run.RunId||observed.RunVersion!=run.RoomGeneration
                        ||observed.Dungeon!=slot.Dungeon||observed.FormBindingsIdentity!=binding.Identity
                        ||origin.ActorKey!=controller.Actor||origin.ControllerCode!=controller.Monster.Code
                        ||origin.DungeonSourceHash!=run.Prepared.SourceHash||origin.LayoutHash!=run.Prepared.Layout.ResourceHash
                        ||origin.ProcSource!=binding.ProcSource))
                    throw Bad("Siroco controller damage stream does not match this actual room");
                if(context.Program.Mode==LocalRaidMode.Normal)
                {
                    if(stream.Run is not {Active:true,NativeController:not null} currentRun||currentRun.FormType!=current
                        ||stream.LastOffset<=0||stream.LastSequence<=0)
                        throw Bad("Siroco terminal lacks damage from this coffin and form");
                }
                else if(!LocalRaidRecruiting.HardDamageCoversRemaining(context.Stage,context.Mechanics))
                    throw Bad("Hard Siroco controller requires remaining shared HP to be depleted or covered by reported damage");
            }
        }
        // The mutable attribution U16 is retained verbatim. It is not summoner, target identityFirst, or authority.
        return new(context,input,binding,controller.Actor,slot.TypeSymbol,form);
    }
    private ImmutableArray<StageOwnerFact> SirocoTerminalFacts(LocalRaidSharedPlanningContext context)
    {
        var witness=context.SirocoTerminal??throw Bad("No source-qualified actual C39 terminal witness");
        var run=context.ProposedRun??throw Bad("No accepted terminal run");
        if(!run.Cleared||witness.Fence!=Fence(context,run)||witness.StageVersion>context.Stage.Version
            ||context.Member is not {} reporter||witness.Reporter!=LocalRaidSharedAdmissionRules.Identity(reporter))throw Bad("Terminal witness left its exact actual run reporter or source prefix");
        var source=Declaration(context.Program,context.Stage.Scope.StageIndex,run.Prepared.Dungeon);
        // Actual mode source ON_CLEAR_DUNGEON owns its terminal symbols and
        // CLEAR PHASE. Neither actor death nor HP0 is fabricated here.
        return [new StageOwnerDungeonState(source.Id,StageDungeonState.Cleared),new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared,source.Id)];
    }
}

public sealed partial class LocalRaidRecruiting
{
    private CommandEffect RuntimeSirocoTerminal(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedRunMember member,LocalRaidSharedSirocoTerminalInput input)
    {
        if(input.Report is null)throw RuntimeBad("Source terminal requires its complete actual C39 report");
        if(!AllLoaded(run)||member.Life!=LocalRaidSharedMemberLife.Ready||!RuntimeQualified(actor,runtime)||member.PersonalScene is {Active:true})
            throw RuntimeBad("Source terminal requires its living actual loaded real member");
        if(run.SourceQualifiedTerminal is {} previous)
        {
            if(previous.Fence==input.Fence&&previous.NativeIdentity==input.NativeIdentity&&previous.Report.Owner==input.Report.Owner
                &&previous.Report.CompleteBody.AsSpan().SequenceEqual(input.Report.CompleteBody.AsSpan()))
                return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run,actor:actor);
            throw RuntimeBad("A committed source terminal cannot be replaced by another native report");
        }
        if(run.Cleared||_runtimeServices is not ILocalRaidSharedSirocoTerminalServices source)throw RuntimeBad("No supported current source terminal consumer");
        var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.SirocoTerminal,runtime.Reservation.Program,runtime.Stage,
            runtime.Mechanics,runtime,run,run,actor,null,Guid.NewGuid(),_runtimeServices.Time.GetTimestamp(),_runtimeServices.Time.GetUtcNow(),runtime.Origin.TimestampFrequency);
        var mode=runtime.Reservation.Program.Mode;
        if(mode==LocalRaidMode.Normal&&!NormalDamageCoversRemaining(runtime.Stage,runtime.Mechanics)
            ||mode==LocalRaidMode.Guide&&!GuideDamageCoversRemaining(runtime)
            ||mode==LocalRaidMode.Hard&&!HardDamageCoversRemaining(runtime.Stage,runtime.Mechanics))
        {
            if(run.PendingSirocoTerminal is {} existing&&existing.Fence==input.Fence&&existing.MatchesWindow(mode,runtime.Mechanics))
            {
                if(existing.Input.NativeIdentity==input.NativeIdentity&&existing.Input.Report.Owner==input.Report.Owner
                    &&existing.Input.Report.CompleteBody.AsSpan().SequenceEqual(input.Report.CompleteBody.AsSpan()))
                    return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run,actor:actor);
                var originalMember=run.Members.SingleOrDefault(row=>row.Identity==existing.Reporter);
                if(originalMember is {Life:LocalRaidSharedMemberLife.Ready}&&originalMember.PersonalScene is not {Active:true}
                    &&RuntimeQualified(existing.Reporter,runtime))
                    throw RuntimeBad("A pending source terminal cannot be replaced by another native report");
            }
            source.PreQualifyPendingSirocoTerminal(context,input);
            var pending=new LocalRaidSharedPendingSirocoTerminal(input.Fence,actor,input);
            if(mode==LocalRaidMode.Guide)pending=pending with {GuideFormVersion=runtime.Mechanics.SirocoForms!.Version,
                GuideDamageGeneration=runtime.Mechanics.SirocoSharedHp!.Streams[227].ResetGeneration};
            var waiting=run with {PendingSirocoTerminal=pending};
            return PublishRuntime(state,runtime with {Runs=runtime.Runs.SetItem(run.PartyId,waiting)},
                LocalRaidSharedRuntimeStatus.MonsterDied,waiting,actor);
        }
        var witness=source.QualifySirocoTerminal(context,input);
        var cleared=run with {Cleared=true,ClearedAtTick=run.ClearedAtTick??_runtimeServices.Time.GetTimestamp(),
            SourceQualifiedTerminal=witness,PendingSirocoTerminal=null};
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.SirocoTerminal,run,cleared,actor,nativeDeathReport:input.Report,sirocoTerminal:witness);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.MonsterDied,cleared,actor);
    }
    private static bool GuideDamageCoversRemaining(LocalRaidSharedRuntime runtime)=>runtime.Stage.Symbols.TryGetValue(226,out int hp)
        &&hp is >0 and <=10000&&runtime.Stage.Symbols.TryGetValue(227,out int damage)&&damage>=hp;
    // Normal only subtracts all three offsets on the Groggy timer. A native
    // terminal can precede that timer. Respect the PVF floor of one without
    // writing the offsets to the aggregate again or manufacturing a death.
    internal static bool NormalDamageCoversRemaining(StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics)
        =>stage.Symbols.TryGetValue(226,out int hp)&&(hp==1||hp>1&&DamageCoversRemaining(stage,mechanics,1));
    internal static bool HardDamageCoversRemaining(StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics)
        =>DamageCoversRemaining(stage,mechanics,0);
    private static bool DamageCoversRemaining(StageExecutionState stage,LocalRaidMechanicsSnapshot mechanics,int floor)
    {
        if(!stage.Symbols.TryGetValue(226,out int hp)||hp>10000)return false;
        if(mechanics.SirocoSharedHp is not {} progress||progress.Scope!=stage.Scope||progress.Values.GetValueOrDefault(226)!=hp)return false;
        if(hp<=0)return progress.Version>1;
        long totalDamage=0;
        foreach(var (key,stream) in progress.Streams)
        {
            if(key is <227 or >229)continue;
            int vmDamage=stage.Symbols.GetValueOrDefault(key);
            if(vmDamage<0||vmDamage!=progress.Values.GetValueOrDefault(key))return false;
            if(vmDamage>0&&(stream.Run is not {Active:true}||stream.LastSequence<=0||stream.LastOffset!=vmDamage))return false;
            if(floor==1&&vmDamage>0&&(stream.Run?.NativeController is null||vmDamage>10000
                ||stream.Run.Dungeon.Value!=100000269+key-227))return false;
            totalDamage+=vmDamage;
        }
        return totalDamage>=hp-floor;
    }
    private bool HasCompletablePendingSirocoTerminal(LocalRaidSharedRuntime? runtime)
        =>FindPendingSirocoCompletion(runtime) is not null;
    private (LocalRaidSharedRun Run,LocalRaidSharedPendingSirocoTerminal Pending,LocalRaidSharedSirocoTerminalWitness Witness)?
        FindPendingSirocoCompletion(LocalRaidSharedRuntime? runtime)
    {
        if(runtime is not {Phase:LocalRaidSharedRuntimePhase.Running,Stage:{Cleared:false,Scope:{RaidType:6,StageIndex:1}}}
            ||LocalRaidSharedSettlementGate.Pending(runtime)||PendingRevival(runtime)||_runtimeServices is not ILocalRaidSharedSirocoTerminalServices source)
            return null;
        bool damageReady=runtime.Reservation.Program.Mode switch {
            LocalRaidMode.Normal=>NormalDamageCoversRemaining(runtime.Stage,runtime.Mechanics),
            LocalRaidMode.Guide=>GuideDamageCoversRemaining(runtime),
            LocalRaidMode.Hard=>HardDamageCoversRemaining(runtime.Stage,runtime.Mechanics),
            _=>false};
        if(!damageReady)return null;
        foreach(var run in runtime.Runs.Values.OrderBy(candidate=>candidate.PartyIndex))
        {
            if(run.PendingSirocoTerminal is not {} pending||run.Cleared||run.SourceQualifiedTerminal is not null
                ||pending.Fence!=ParticipationFence(runtime,run)||!pending.MatchesWindow(runtime.Reservation.Program.Mode,runtime.Mechanics)||!AllLoaded(run)
                ||run.Members.SingleOrDefault(row=>row.Identity==pending.Reporter) is not {Life:LocalRaidSharedMemberLife.Ready} reporter
                ||reporter.PersonalScene is {Active:true}||!RuntimeQualified(pending.Reporter,runtime))
                continue;
            var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.SirocoTerminal,runtime.Reservation.Program,runtime.Stage,
                runtime.Mechanics,runtime,run,run,pending.Reporter,null,Guid.NewGuid(),_runtimeServices.Time.GetTimestamp(),
                _runtimeServices.Time.GetUtcNow(),runtime.Origin.TimestampFrequency);
            try{return(run,pending,source.QualifySirocoTerminal(context,pending.Input));}
            catch(InvalidDataException){continue;}
        }
        return null;
    }
    private CommandEffect CompletePendingSirocoTerminal(LocalRaidRecruitingState state,Guid raidId,
        LocalRaidSharedRuntimeStatus status=LocalRaidSharedRuntimeStatus.MonsterDied)
    {
        if(!state.Runtimes.TryGetValue(raidId,out var runtime)||FindPendingSirocoCompletion(runtime) is not {} completion)
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime);
        var (run,pending,witness)=completion;
        var cleared=run with {Cleared=true,ClearedAtTick=run.ClearedAtTick??_runtimeServices!.Time.GetTimestamp(),
            SourceQualifiedTerminal=witness,PendingSirocoTerminal=null};
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.SirocoTerminal,run,cleared,pending.Reporter,
            nativeDeathReport:pending.Input.Report,sirocoTerminal:witness);
        return PublishRuntime(state,planned,status,cleared,pending.Reporter);
    }
    private static bool ValidSirocoTerminalPublication(LocalRaidRecruitingState before,LocalRaidRecruitingState next)
    {
        foreach(var runtime in next.Runtimes.Values)
            foreach(var run in runtime.Runs.Values)
            {
                var old=before.Runtimes.GetValueOrDefault(runtime.RaidId)?.Runs.GetValueOrDefault(run.PartyId);
                if(old?.RunId!=run.RunId)old=null;
                if(run.PendingSirocoTerminal is {} pending&&(!run.Occupies||run.Cleared||run.SourceQualifiedTerminal is not null
                    ||runtime.Stage.Scope is not {RaidType:6,StageIndex:1}||pending.Fence!=ParticipationFence(runtime,run)
                    ||!run.Members.Any(member=>member.Identity==pending.Reporter)))return false;
                if(run.SourceQualifiedTerminal is not {} proof){if(old?.SourceQualifiedTerminal is not null)return false;continue;}
                if(!run.Cleared||runtime.Stage.Scope.RaidType!=6||proof.Fence.RaidId!=runtime.RaidId||proof.Fence.RuntimeGeneration!=runtime.Generation
                    ||proof.Fence.PartyId!=run.PartyId||proof.Fence.RunId!=run.RunId||proof.Fence.RoomGeneration!=run.RoomGeneration
                    ||proof.Fence.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration||proof.Fence.SourceIdentity!=runtime.Stage.Scope.SourceIdentity
                    ||proof.Fence.LayoutHash!=run.Prepared.Layout.ResourceHash||!run.Members.Any(member=>LocalRaidSharedAdmissionRules.Identity(member.Identity)==proof.Reporter)
                    ||old is not null&&!old.DeadActors.SetEquals(run.DeadActors)||old?.SourceQualifiedTerminal is {} previous&&!ReferenceEquals(previous,proof))return false;
            }
        return true;
    }
}
