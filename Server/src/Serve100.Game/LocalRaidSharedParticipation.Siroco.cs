using System.Collections.Immutable;

namespace Serve100.Game;

// Immutable contribution proof, not a sibling dungeon clear or dynamic monster birth.
public sealed record LocalRaidSharedSirocoFinalParticipationProof(LocalRaidSharedPhaseEffect PhaseSuccess,
    LocalRaidSharedEndedEffect Completed,LocalRaidSharedKickEffect SourceRetirement,long BeforeStageVersion,long AfterStageVersion,
    int SharedHpAtTerminal,int SourceSuccessValue)
{public string Policy=>"SharedSirocoFinalParticipationV1";}

public sealed partial class LocalRaidRecruiting
{
    private static ImmutableDictionary<Guid,LocalRaidSharedSirocoFinalParticipationProof> SharedSirocoFinalCredits(
        LocalRaidSharedRuntime before,LocalRaidSharedRuntime after,LocalRaidSharedRun? proposed,
        ImmutableArray<LocalRaidSharedSourceEffect> effects,LocalRaidSharedDeathReport? report,ushort? reportingUid)
    {
        var none=ImmutableDictionary<Guid,LocalRaidSharedSirocoFinalParticipationProof>.Empty;
        var mode=before.Reservation.Program.Mode;
        if(proposed?.SourceQualifiedTerminal is not {} witness||before.Stage.Scope is not {RaidType:6,StageIndex:1}
            ||before.Stage.Cleared||!after.Stage.Cleared||after.Stage.Scope!=before.Stage.Scope||after.Phase!=LocalRaidSharedRuntimePhase.Ended)
            return none;
        int afterHp=after.Stage.Symbols.GetValueOrDefault(226);
        int afterSuccess=after.Stage.Symbols.GetValueOrDefault(231);
        if(mode==LocalRaidMode.Normal)
        {
            if(!NormalDamageCoversRemaining(before.Stage,before.Mechanics)
                ||afterHp!=before.Stage.Symbols.GetValueOrDefault(226)||afterSuccess!=1)return none;
        }
        else if(mode==LocalRaidMode.Hard)
        {
            if(afterHp>0)return none;
        }
        else return none;
        var phase=effects.OfType<LocalRaidSharedPhaseEffect>().SingleOrDefault(value=>value.Scope==before.Stage.Scope&&value.NextStage is null);
        var ended=effects.OfType<LocalRaidSharedEndedEffect>().SingleOrDefault(value=>value.Scope==before.Stage.Scope&&value.Reason==LocalRaidSharedEndReason.Completed);
        if(phase is null||ended is null)return none;
        if(!before.Runs.TryGetValue(witness.Fence.PartyId,out var reporter)||reporter.RunId!=proposed.RunId
            ||witness.Fence!=ParticipationFence(before,reporter)||witness.StageVersion!=before.Stage.Version||!proposed.Cleared
            ||reportingUid!=witness.Reporter.Uid||report is null||report.Owner!=witness.Report.Owner
            ||!report.CompleteBody.AsSpan().SequenceEqual(witness.Report.CompleteBody.AsSpan())
            ||!reporter.Members.Any(member=>member.Life==LocalRaidSharedMemberLife.Ready
                &&LocalRaidSharedAdmissionRules.Identity(member.Identity)==witness.Reporter)
            ||before.Mechanics.SirocoForms?.BindingsIdentity!=witness.BindingsIdentity)
            throw new InvalidDataException("Shared Siroco final contribution left its exact source-qualified terminal witness");
        var result=none.ToBuilder();
        foreach(var run in before.Runs.Values)
        {
            if(run.RunId==reporter.RunId||!run.Entered||run.Prepared is not {RaidType:6,StageIndex:1}
                ||!LocalRaidSirocoModeSource.IsFinal(mode,run.Prepared.Dungeon)
                ||!run.Members.Any(member=>member.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead))continue;
            var fence=ParticipationFence(before,run);
            var retirement=effects.OfType<LocalRaidSharedKickEffect>().SingleOrDefault(value=>value.Scope==before.Stage.Scope
                &&value.Policy==StageKickPolicy.NoPenalty&&value.Targets.Contains(fence));
            if(retirement is null)continue;
            if(!after.Runs.TryGetValue(run.PartyId,out var retained)||retained.RunId!=run.RunId
                ||retained.Cleared!=run.Cleared||!retained.DeadActors.SetEquals(run.DeadActors))
                throw new InvalidDataException("Shared final participation cannot manufacture a sibling run clear or monster death");
            result.Add(run.RunId,new(phase,ended,retirement,before.Stage.Version,after.Stage.Version,afterHp,afterSuccess));
        }
        return result.ToImmutable();
    }
    private static LocalRaidSharedRunFence ParticipationFence(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
        =>new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,run.RoomGeneration,
            runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash);
    private static bool ValidSirocoFinalEvidence(LocalRaidSharedRuntime? before,LocalRaidSharedRuntime after,LocalRaidSharedClearEvidence evidence)
    {
        if(!Enum.IsDefined(evidence.Basis))return false;
        if(evidence.Basis==LocalRaidSharedClearBasis.SourceKickClear&&evidence.SourceClearProof.IsEmpty)return false;
        if(evidence.Basis is not (LocalRaidSharedClearBasis.SharedSirocoFinalParticipationV1 or LocalRaidSharedClearBasis.SourceQualifiedSirocoTerminal))
            return evidence.SharedTerminalWitness is null&&evidence.SharedTerminalSuccess is null;
        var w=evidence.SharedTerminalWitness;
        if(w is null||evidence.StageIndex!=1||!LocalRaidSirocoModeSource.IsFinal(after.Reservation.Program.Mode,evidence.Dungeon)
            ||after.Stage.Scope.RaidType!=6||w.Fence.RaidId!=evidence.Fence.RaidId||w.Fence.RuntimeGeneration!=evidence.Fence.RuntimeGeneration
            ||w.Fence.PhaseGeneration!=evidence.Fence.PhaseGeneration||w.Fence.SourceIdentity!=evidence.Fence.SourceIdentity)return false;
        if(evidence.Basis==LocalRaidSharedClearBasis.SourceQualifiedSirocoTerminal)
            return w.Fence==evidence.Fence&&evidence.SharedTerminalSuccess is null&&evidence.NativeDeathReport is {} native
                &&evidence.ReportingUid==w.Reporter.Uid&&native.Owner==w.Report.Owner
                &&native.CompleteBody.AsSpan().SequenceEqual(w.Report.CompleteBody.AsSpan());
        var p=evidence.SharedTerminalSuccess;
        var mode=after.Reservation.Program.Mode;
        if(p is null||evidence.NativeDeathReport is not null||!evidence.SourceClearProof.IsEmpty||w.Fence.RunId==evidence.Fence.RunId
            ||!(mode switch {LocalRaidMode.Normal=>p.SharedHpAtTerminal is >=1 and <=10000&&p.SourceSuccessValue==1,
                LocalRaidMode.Hard=>p.SharedHpAtTerminal<=0&&p.SourceSuccessValue is 0 or 1,_=>false})
            ||p.BeforeStageVersion!=w.StageVersion
            ||p.AfterStageVersion<=p.BeforeStageVersion||p.AfterStageVersion>after.Stage.Version
            ||p.PhaseSuccess.Scope!=p.Completed.Scope||p.PhaseSuccess.Scope!=p.SourceRetirement.Scope
            ||p.PhaseSuccess.Scope!=after.Stage.Scope||p.PhaseSuccess.NextStage is not null||p.Completed.Reason!=LocalRaidSharedEndReason.Completed
            ||p.SourceRetirement.Policy!=StageKickPolicy.NoPenalty||!p.SourceRetirement.Targets.Contains(evidence.Fence))return false;
        if(before?.Participation.ClearEvidence.Values.Any(old=>ReferenceEquals(old,evidence))==true)return true;
        if(before is null||before.Stage.Version!=p.BeforeStageVersion||after.Stage.Version!=p.AfterStageVersion
            ||before.Mechanics.SirocoForms?.BindingsIdentity!=w.BindingsIdentity
            ||!before.Runs.TryGetValue(w.Fence.PartyId,out var reporter)||ParticipationFence(before,reporter)!=w.Fence
            ||!reporter.Members.Any(member=>member.Life==LocalRaidSharedMemberLife.Ready
                &&LocalRaidSharedAdmissionRules.Identity(member.Identity)==w.Reporter)
            ||!before.Runs.TryGetValue(evidence.Fence.PartyId,out var run)||ParticipationFence(before,run)!=evidence.Fence||!run.Entered
            ||run.Prepared.Dungeon!=evidence.Dungeon||run.Prepared.SourceHash!=evidence.DungeonSourceHash
            ||run.ActorFirst!=evidence.ActorFirst||run.ActorHighWater!=evidence.ActorHighWater
            ||!run.Members.Where(member=>member.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead)
                .Select(member=>member.Identity.Uid).SequenceEqual(evidence.Participants))return false;
        bool validTerminalSymbols=mode switch
        {
            LocalRaidMode.Normal=>NormalDamageCoversRemaining(before.Stage,before.Mechanics)
                &&before.Stage.Symbols.GetValueOrDefault(226)==p.SharedHpAtTerminal
                &&after.Stage.Symbols.GetValueOrDefault(226)==p.SharedHpAtTerminal&&after.Stage.Symbols.GetValueOrDefault(231)==1,
            LocalRaidMode.Hard=>after.Stage.Symbols.GetValueOrDefault(226)==p.SharedHpAtTerminal
                &&after.Stage.Symbols.GetValueOrDefault(231)==p.SourceSuccessValue,
            _=>false
        };
        return after.Runs.TryGetValue(run.PartyId,out var retained)&&retained.RunId==run.RunId&&retained.Cleared==run.Cleared
            &&retained.DeadActors.SetEquals(run.DeadActors)&&after.Stage.Cleared&&validTerminalSymbols;
    }
}
