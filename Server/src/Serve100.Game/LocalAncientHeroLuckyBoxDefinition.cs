using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Native types and result grades are one-based; weights remain the exact PVF integers.</summary>
public sealed record LocalLuckyBoxWeight(byte Value,uint Weight);
public sealed record LocalLuckyBoxReward(LocalItemTemplate Template,uint Count,uint Weight,uint Flag)
{
    public byte EnchantUpgradeCount { get; init; }
}
public sealed record LocalAncientHeroLuckyBoxDefinition(LocalItemTemplate Source,string ConfigurationHash,
    ImmutableArray<LocalLuckyBoxWeight> Types,
    ImmutableDictionary<byte,ImmutableArray<LocalLuckyBoxWeight>> Grades,
    ImmutableDictionary<byte,ImmutableArray<LocalLuckyBoxReward>> Rewards,
    ImmutableDictionary<byte,uint> TreasureGaugeIncrements,uint TreasureGaugeMaximum,uint MultiOpenMultiplier,
    ImmutableArray<LocalLuckyBoxReward> LimitedRewards)
{
    public ImmutableDictionary<uint,string> RewardNames { get; init; } = ImmutableDictionary<uint,string>.Empty;
    public bool AllowTown { get; init; }
    public bool IsClient110DanjinJar { get; init; }
}
public interface ILocalAncientHeroLuckyBoxCatalog
{
    LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint template);
}
