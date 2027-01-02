using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalExperiencePresentation(ulong Experience,uint MasteryLevel,ulong MasteryExperience);

// Read-only prepared resources, never an additional durable experience owner.
// The existing cumulative EXP remains authoritative, including old level100 saves.
public sealed class LocalExperiencePresentationPolicy
{
    public ulong MaximumExperience {get;}
    public ImmutableArray<ulong> MasteryCosts {get;}
    public byte MaximumLevel {get;}
    public LocalExperiencePresentationPolicy(ulong maximumExperience,ImmutableArray<ulong> masteryCosts,byte maximumLevel=LocalProgressionRules.MaximumLevel)
    {
        if(maximumExperience==0||maximumExperience>long.MaxValue||masteryCosts.IsDefaultOrEmpty
            ||masteryCosts.Any(n=>n==0||n>long.MaxValue)||maximumLevel<LocalContentPhaseRules.MinimumSupportedLevelCap)
            throw new InvalidDataException("Invalid native experience presentation resources");
        MaximumExperience=maximumExperience;MasteryCosts=masteryCosts;MaximumLevel=maximumLevel;
    }
    public LocalExperiencePresentation Project(byte level,ulong cumulative)
    {
        if(level<MaximumLevel)return new(cumulative,0,0);
        ulong remaining=cumulative>MaximumExperience?cumulative-MaximumExperience:0;
        uint mastery=0;
        foreach(ulong cost in MasteryCosts)
        {
            if(remaining<cost)return new(Math.Min(cumulative,MaximumExperience),mastery,remaining);
            remaining-=cost;mastery++;
        }
        // Native0551F330 clamps the next-level cost lookup to row305.
        ulong last=MasteryCosts[^1],extra=remaining/last;
        if(extra>uint.MaxValue-mastery)throw new InvalidDataException("Mastery level exceeds native U32");
        return new(Math.Min(cumulative,MaximumExperience),mastery+(uint)extra,remaining%last);
    }
}
