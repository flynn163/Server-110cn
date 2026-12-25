using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWeiyangOddSource(string Path,string Hash);
public sealed record LocalWeiyangOddTemplate(uint TemplateId,byte SubType,byte Rarity,string AttachType,
    ImmutableArray<string> MountingSlots,LocalWeiyangOddSource Source);
public sealed record LocalWeiyangOddOptionDefinition(string Key,string MountingSlot,
    ImmutableArray<int> NativeColumns,LocalWeiyangOddSource Source)
{
    /// <summary>Fame tier from odddata.etc (1=76/2=68/3=56 max fame per option); 0 when the resource has no fame column.</summary>
    public int FameTier {get;init;}
}
public sealed record LocalWeiyangOddOptionResources(int OddPowerSeparation,int IncreaseHpPerOddPower,
    ImmutableDictionary<(string Key,string Slot),LocalWeiyangOddOptionDefinition> Definitions,LocalWeiyangOddSource Source)
{
    /// <summary>[max fame by tier] table (tier → maximum fame for a full-value option).</summary>
    public ImmutableDictionary<int,int> MaxFameByTier {get;init;}=ImmutableDictionary<int,int>.Empty;
}
public sealed record LocalWeiyangOddOptionBand(string Key,int Minimum,int Maximum,uint Weight);
public sealed record LocalWeiyangOddSpecialPool(ImmutableArray<int> NativeHeader,
    ImmutableArray<LocalWeiyangOddOptionBand> Bands);
public sealed record LocalWeiyangOddFloorPool(int Floor,
    ImmutableDictionary<string,ImmutableArray<LocalWeiyangOddOptionBand>> Pools,
    LocalWeiyangOddSpecialPool SpecialRed,LocalWeiyangOddSource Source);
public sealed record LocalWeiyangOddMaterial(uint TemplateId,uint Count);
public sealed record LocalWeiyangOddCompoundCost(string OddType,string Rarity,
    ImmutableArray<LocalWeiyangOddMaterial> OnlyMaterial,ImmutableArray<LocalWeiyangOddMaterial> Materials);
public sealed record LocalWeiyangOddTransition(string Kind,ImmutableArray<string> Inputs,ImmutableArray<uint> Weights);
public sealed record LocalWeiyangOddCompoundStrategy(uint Weight,string Strategy,string GradeStrategy);
public sealed record LocalWeiyangOddCompoundOutput(uint TemplateId,string TradeType,int OptionCount,ImmutableArray<string> MountingSlots);
public sealed record LocalWeiyangOddRarityWeight(string Rarity,uint Weight);
public sealed record LocalWeiyangOddCompoundResources(ImmutableArray<LocalWeiyangOddCompoundCost> Costs,
    ImmutableArray<LocalWeiyangOddTransition> RealTransitions,ImmutableArray<LocalWeiyangOddTransition> VirtualTransitions,
    ImmutableArray<LocalWeiyangOddCompoundStrategy> VirtualStrategies,ImmutableArray<LocalWeiyangOddCompoundOutput> RealOutputs,
    ImmutableArray<LocalWeiyangOddCompoundOutput> VirtualOutputs,ImmutableArray<uint> CompassTradeFusionWeights,
    ImmutableArray<int> SingleFusionOptionIds,ImmutableArray<int> PartyFusionOptionIds,
    ImmutableArray<LocalWeiyangOddRarityWeight> RealFusionWeights,LocalWeiyangOddSource Source)
{
    public ImmutableDictionary<uint,string> FusionMaterialRarities {get;init;}=ImmutableDictionary<uint,string>.Empty;
}
public sealed record LocalWeiyangOddSealException(string OddType,uint Material,ImmutableDictionary<string,uint> Costs);
public sealed record LocalWeiyangOddSealGrades(string OddType,uint Material,ImmutableDictionary<int,uint> Costs);
public sealed record LocalWeiyangOddSealResources(ImmutableArray<LocalWeiyangOddSealException> Exceptions,
    ImmutableArray<LocalWeiyangOddSealGrades> Grades,LocalWeiyangOddSource Source);
public sealed record LocalWeiyangOddDisjointReward(string OddType,string Rarity,LocalWeiyangOddMaterial Reward);
public sealed record LocalWeiyangOddDisjointResources(ImmutableArray<LocalWeiyangOddDisjointReward> Rewards,LocalWeiyangOddSource Source);

/// <summary>Prepared immutable resource facts only; native column meanings and random algorithms remain separate.</summary>
public interface ILocalWeiyangOddCatalog
{
    LocalWeiyangOddTemplate? GetTemplate(uint template);
    LocalWeiyangOddOptionDefinition? GetOption(string key,string mountingSlot);
    LocalWeiyangOddOptionResources GetOptionResources();
    LocalWeiyangOddFloorPool? GetFloorPool(int floor);
    LocalWeiyangOddCompoundResources GetCompoundResources();
    LocalWeiyangOddSealResources GetSealResources();
    LocalWeiyangOddDisjointResources GetDisjointResources();
}
