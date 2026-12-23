using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>风暴指南各档使用独立地图。选图可指定首图或当前难度的子图。</summary>
public static class Client110StormGuide
{
    public static readonly ImmutableArray<uint> StormWrathWeeklyRoutes = [100003221u, 100003220u, 100003294u];
    public static readonly ImmutableArray<uint> StormWrathNormalRoutes = [100003295u, 100003296u, 100003297u];
    public static readonly ImmutableArray<uint> StormCastleRoutes = [400002192u, 400002193u];

    public static ImmutableArray<uint>? GuideDifficultyRoutes(uint id)
        => StormWrathWeeklyRoutes.Contains(id) ? StormWrathWeeklyRoutes
            : StormWrathNormalRoutes.Contains(id) ? StormWrathNormalRoutes
            : StormCastleRoutes.Contains(id) ? StormCastleRoutes : null;

    public static uint? Resolve(uint requested, byte difficulty)
    {
        if (GuideDifficultyRoutes(requested) is not { } routes) return requested;
        if (difficulty >= routes.Length || (requested != routes[0] && requested != routes[difficulty])) return null;
        return routes[difficulty];
    }
}
