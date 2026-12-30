namespace Serve100.Game;

public enum Client110WeeklyContent : byte { None, Ispins, DimensionCloister, DuskyIsland, PreBakal, Bakal }

public readonly record struct Client110LegionBonus(bool Custom = false, bool Fusion = false, uint Cubes = 0);

public static class Client110LegionRewards
{
    // 15、16 号因果卡仍使用三阶奖励池。仅 17 号卡的末阶段发因果奖励。
    public static int DuskyRewardTier(int tier, int phase) =>
        tier == 3 && phase < 2 ? 2 : tier;

    // 三个军团的 [reward data] 按同一行选奖，不能把各列当成独立概率。
    // 参数 tier 从 0 开始，roll 取 [0,10000)。不含基础必得物。
    public static Client110LegionBonus Draw(Client110WeeklyContent content, int tier, uint roll)
    {
        if (roll >= 10_000) throw new ArgumentOutOfRangeException(nameof(roll));
        return (content, tier) switch
        {
            (Client110WeeklyContent.Ispins, 0 or 1) => new(Fusion: roll < 125),
            (Client110WeeklyContent.Ispins, 2) => new(Custom: roll < 2000, Fusion: roll is >= 2000 and < 2125),
            (Client110WeeklyContent.DimensionCloister, 0 or 1) => new(Fusion: roll < 167),
            (Client110WeeklyContent.DimensionCloister, 2) => new(Custom: roll < 2000, Fusion: roll is >= 2000 and < 2167),
            (Client110WeeklyContent.DimensionCloister, 3) => new(Custom: roll < 2000,
                Fusion: roll is >= 4000 and < 4167, Cubes: roll is >= 1500 and < 4000 ? 1u : 0u),
            (Client110WeeklyContent.DuskyIsland, 0) => default,
            (Client110WeeklyContent.DuskyIsland, 1) => new(Custom: roll < 2000, Fusion: roll is >= 2000 and < 2100),
            (Client110WeeklyContent.DuskyIsland, 2) => new(Custom: roll < 4000, Fusion: roll is >= 4000 and < 4500),
            (Client110WeeklyContent.DuskyIsland, 3) => new(Fusion: roll is >= 2100 and < 3100,
                Cubes: roll < 1300 ? 2u : roll < 2100 ? 3u : 0u),
            _ => throw new ArgumentOutOfRangeException(nameof(tier))
        };
    }
}
