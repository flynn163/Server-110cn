using System.Collections.Immutable;

namespace Serve100.Game;

// The original LocalPartyWorld session owns this canonical state. Player
// LocalDungeonState values are projections and never authorize solo mutation.
public sealed record LocalPartyDungeonCohort(LocalPartyRoster Roster,LocalDungeonState Run,
    ImmutableHashSet<Guid> Loaded,long RoomGeneration,long LoadingStarted)
{
    public LocalGuildPartyDungeonPendingEvent? PendingGuildEvent {get;init;}
    // Set only by the leader's targeted 110CN C15 at Poongjin. Never a general party gate override.
    internal bool FollowTrainingLeader {get;init;}
}

internal sealed record LocalPartyDungeonWorldState(ImmutableDictionary<Guid,LocalPartyDungeonCohort> Cohorts) : IModuleState
{
    public static LocalPartyDungeonWorldState Empty {get;}=new(ImmutableDictionary<Guid,LocalPartyDungeonCohort>.Empty);
}

public sealed record LocalPartyDungeonMemberProjection(LocalPartyIdentity Identity,IModuleOutcome Outcome)
{
    public Client110PartyClearProgress? ClearProgress {get;init;}
}
public sealed record LocalPartyDungeonResult(bool Accepted,string Status,string? Reason,LocalPartyRoster? Roster,
    ImmutableArray<LocalPartyDungeonMemberProjection> Members,bool LoadingReleased=false)
{
    public LocalPartyChange? PartyChange {get;init;}
    internal LocalPartyDungeonCohort? Barrier {get;init;}
}

internal sealed record LocalPartyDungeonPublication(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
{
    public string Status=>"SharedDungeonPublished";
}
