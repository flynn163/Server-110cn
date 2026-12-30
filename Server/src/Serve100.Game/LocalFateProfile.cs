using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public LocalFateProfile Fate { get; init; }=LocalFateProfile.Empty;
}

public sealed record LocalFateProfile
{
    public static LocalFateProfile Empty { get; }=new();
    public int ArchangelPoints { get; init; }
    public ImmutableArray<int> Blessings { get; init; }=[0,0,0,0,0,0,0];
    public ImmutableArray<int> Sins { get; init; }=[0,0,0,0,0,0,0];
    public int StoryCount { get; init; }
    public string StoryWeek { get; init; }="";
    public int FullClears { get; init; }
    public ImmutableArray<int> EquippedEffects { get; init; }=[0,0,0];
    public LocalFateRun? Run { get; init; }
    public ImmutableHashSet<string> DailyClaims { get; init; }=ImmutableHashSet<string>.Empty;
    public bool Equals(LocalFateProfile? other)=>other is not null && ArchangelPoints==other.ArchangelPoints
        && Blessings.SequenceEqual(other.Blessings) && Sins.SequenceEqual(other.Sins) && StoryCount==other.StoryCount
        && StoryWeek==other.StoryWeek && FullClears==other.FullClears && EquippedEffects.SequenceEqual(other.EquippedEffects)
        && DailyClaims.SetEquals(other.DailyClaims) && Equals(Run,other.Run);
    public override int GetHashCode()=>HashCode.Combine(ArchangelPoints,StoryCount,StoryWeek,FullClears);
}

public sealed record LocalFateGroundDrop(uint ObjectKey,ushort SceneSlot,int Phase,int EffectId,
    LocalItemTemplate Template,ushort X,ushort Y,bool Claimed=false)
{
    public string RuleHash { get; init; }="";
    public string NodeKey { get; init; }="";
    public string PickupBody { get; init; }="";
}

/// <summary>Durable plan and accepted client-delegated activity facts, never a second live session owner.</summary>
public sealed record LocalFateRun(Guid RunId,string ResourceHash,ImmutableArray<int> Presets)
{
    // Zero retains the original reward plan, including unfinished runs from earlier builds.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte Client110Tier { get; init; }
    public uint EventId { get; init; }
    public uint DungeonId { get; init; }
    public ImmutableArray<LocalFatePhaseReward> PhaseRewards { get; init; }=[];
    public ImmutableArray<LocalFateCollectionItem> Collection { get; init; }=[];
    public ImmutableHashSet<string> ShopNodes { get; init; }=ImmutableHashSet<string>.Empty;
    public ImmutableHashSet<int> ShopProducts { get; init; }=ImmutableHashSet<int>.Empty;
    public int Phase { get; init; }
    public int? LastNode { get; init; }
    public ImmutableHashSet<int> CompletedPhases { get; init; }=ImmutableHashSet<int>.Empty;
    public ImmutableDictionary<string,string> CompletedNodes { get; init; }=ImmutableDictionary<string,string>.Empty;
    public int EarnedPoints { get; init; }
    public bool Dead { get; init; }
    public bool Settled { get; init; }
    public string DeathBody { get; init; }="";
    public string ResultBody { get; init; }="";
    public string SettlementDay { get; init; }="";
    public string SettlementCause { get; init; }="";
    public ImmutableArray<LocalFatePhaseReward> PendingRewards { get; init; }=[];
    public ImmutableArray<LocalFatePhaseReward> DeliveredRewards { get; init; }=[];
    public ImmutableArray<LocalFateGroundDrop> Drops { get; init; }=[];
    public bool Equals(LocalFateRun? other)=>other is not null && RunId==other.RunId && ResourceHash==other.ResourceHash
        && Client110Tier==other.Client110Tier && Presets.SequenceEqual(other.Presets) && EventId==other.EventId && DungeonId==other.DungeonId
        && PhaseRewards.SequenceEqual(other.PhaseRewards) && Collection.SequenceEqual(other.Collection)
        && ShopNodes.SetEquals(other.ShopNodes) && ShopProducts.SetEquals(other.ShopProducts)
        && Phase==other.Phase && LastNode==other.LastNode && CompletedPhases.SetEquals(other.CompletedPhases)
        && CompletedNodes.Count==other.CompletedNodes.Count && CompletedNodes.All(pair=>other.CompletedNodes.GetValueOrDefault(pair.Key)==pair.Value)
        && EarnedPoints==other.EarnedPoints && Dead==other.Dead && Settled==other.Settled && DeathBody==other.DeathBody
        && ResultBody==other.ResultBody && SettlementDay==other.SettlementDay && SettlementCause==other.SettlementCause
        && PendingRewards.SequenceEqual(other.PendingRewards) && DeliveredRewards.SequenceEqual(other.DeliveredRewards)
        && Drops.SequenceEqual(other.Drops);
    public override int GetHashCode()=>HashCode.Combine(RunId,ResourceHash,Phase,LastNode,EarnedPoints,Dead,Settled);
}

public sealed record LocalFateCollectionOrigin(string Source,Guid RunId,string RuleHash,int Phase,int Node,
    uint ObjectKey,int EffectId,uint TemplateId,ushort Slot,string Body);
