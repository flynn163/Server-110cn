namespace Serve100.Game;

/// <summary>Private source-bound return barrier in the actual player's queue.
/// A client cannot create this proof by sending town coordinates.</summary>
public sealed class LocalRaidSharedTownRecovery:IModuleState
{
    private LocalRaidSharedTownRecovery(LocalPlayerIdentity identity,Guid raid,Guid run,long revision,LocalTownPoint point,bool observed,bool restored)
    {Identity=identity;RaidId=raid;RunId=run;MinimumRevision=revision;Point=point;PositionObserved=observed;Restored=restored;}
    public LocalPlayerIdentity Identity {get;}
    public Guid RaidId {get;}
    public Guid RunId {get;}
    public long MinimumRevision {get;}
    public LocalTownPoint Point {get;}
    public bool PositionObserved {get;}
    public bool Restored {get;}
    internal static LocalRaidSharedTownRecovery Create(LocalRaidSharedPlayerProjection previous,Guid run,long revision,LocalTownPoint point)
        =>new(previous.Identity,previous.Runtime!.RaidId,run,revision,point,false,false);
    internal LocalRaidSharedTownRecovery Observe(LocalTownPoint point)=>new(Identity,RaidId,RunId,MinimumRevision,point,true,false);
    internal LocalRaidSharedTownRecovery Confirm()=>new(Identity,RaidId,RunId,MinimumRevision,Point,true,true);
    public static bool RestoredOzmaGuidePhaseOne(Guid owner,SessionSnapshot snapshot)
        =>RestoredOzmaPhaseOne(owner,snapshot);
    public static bool RestoredOzmaPhaseOne(Guid owner,SessionSnapshot snapshot)
        =>snapshot.Get<LocalRaidSharedPlayerProjection>()?.Runtime?.Stage.Scope.RaidType==7&&RestoredPhaseOne(owner,snapshot);
    public static bool RestoredPhaseOne(Guid owner,SessionSnapshot snapshot)
    {
        if(snapshot.Get<LocalRaidSharedTownRecovery>() is not {Restored:true} recovery||!recovery.Current(owner,snapshot)
            ||snapshot.Get<LocalRaidSharedPlayerProjection>() is not {Runtime:{Phase:LocalRaidSharedRuntimePhase.Running,
                Stage.Scope.RaidType:6 or 7} runtime} projection
            ||!LocalRaidModeRules.Supported(runtime.Stage.Scope.RaidType,runtime.Reservation.Program.Mode)
            ||projection.Identity!=recovery.Identity||runtime.RaidId!=recovery.RaidId
            ||!LocalRaidLobbyRules.SameArea(recovery.Point,runtime.Reservation.Lobby.WaitingPoint)
            ||!runtime.SettledCompletions.TryGetValue(0,out var settlement))return false;
        // The phase clock retires the old run. Its recorded clear still binds this
        // player's return, even after the phase-two world has discarded its rooms.
        return runtime.Participation.ClearEvidence.TryGetValue(new(settlement.PhaseGeneration,recovery.RunId),out var cleared)
            &&cleared.StageIndex==0&&cleared.Participants.Contains(recovery.Identity.Uid)
            &&(projection.Run is null||projection.Run.RunId==recovery.RunId&&!projection.Run.Occupies);
    }
    public bool Current(Guid owner,SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        if(account?.Selected is not {} character||channel is not {Ready:true})return false;
        return owner==Identity.OwnerGuid&&account.OwnerGuid==owner&&account.Account==Identity.Account&&account.Epoch==Identity.Epoch
            &&character.Id==Identity.Uid&&character.Revision>=MinimumRevision
            &&channel.SelectionGeneration==Identity.SelectionGeneration
            &&LocalRaidLobbyRules.SameArea(channel.Position,Point)
            &&snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle};
    }
}
