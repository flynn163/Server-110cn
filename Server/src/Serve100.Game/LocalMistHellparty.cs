using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// 110CN 神界白海「迷雾注视度」账号级每日状态（每日凌晨 06:00 切日重置）。
/// </summary>
public sealed record LocalMistHellpartyState(
    long Day = 0,
    int Gauge = 0,
    byte UsedRewards = 0)
{
    public static LocalMistHellpartyState Empty { get; } = new(0, 0, 0);
}

/// <summary>
/// PVF <c>etc/hellparty.etc</c> 迷雾注视度参数快照。
/// </summary>
public sealed record LocalMistHellpartyConfig(
    int GuideLine,
    int BaseRisingValue,
    ImmutableArray<double> PartyRates,
    ImmutableArray<double> DailyRates,
    byte DailyRewardLimit)
{
    public static LocalMistHellpartyConfig Default { get; } = new(
        GuideLine: 100,
        BaseRisingValue: 6,
        PartyRates: [1.0, 1.15, 1.3, 1.45],
        DailyRates: [1.05, 1.2, 1.4, 1.6],
        DailyRewardLimit: LocalMistHellpartyRules.DefaultDailyRewardLimit);
}

/// <summary>
/// 110CN 神界白海普通地下城「迷雾注视度 / 迷雾异常现象」核心规则与账号级状态操作。
/// 对齐客户端 DNF.exe <c>0x3fb9380</c>（N2427 5B）、<c>0x4b8530</c>（剩余次数 = limit - used）及 <c>0x4b82d0</c>（单人/全队平均注视度激活）。
/// </summary>
public static class LocalMistHellpartyRules
{
    public const int DefaultGuideLine = 100;
    public const int DefaultBaseRisingValue = 6;
    public const byte DefaultDailyRewardLimit = 5;

    // PVF etc/hellparty.etc 组 252 / 253：迷雾异常房 Phase2 掉落假人
    public const uint DropDummyCodePrimary = 109016105u;
    public const uint DropDummyCodeSecondary = 109016106u;

    // 神界白海 6 张普通地下城（均含 [increase Mist hell gage] 与 [WatchValue] 迷雾异常迷宫）
    public const uint WhiteCloudLighthouseDungeonId = 100003306u;
    public const uint FallingRainWaterfallDungeonId = 100003307u;
    public const uint IllusionDuskyIslandDungeonId = 100003308u;
    public const uint MistPlateauDungeonId = 100003309u;
    public const uint BattleBicornDungeonId = 100003310u;
    public const uint SnakeTreeDungeonId = 100003311u;

    private static volatile LocalMistHellpartyConfig _config = LocalMistHellpartyConfig.Default;

    // 无持久化 store（如轻量单元测试）下的账号级进程内状态回退表。
    private static readonly ConcurrentDictionary<string, LocalMistHellpartyState> FallbackStates =
        new(StringComparer.OrdinalIgnoreCase);

    public static LocalMistHellpartyConfig CurrentConfig => _config;

    public static void Configure(LocalMistHellpartyConfig? config)
    {
        if (config is null)
        {
            _config = LocalMistHellpartyConfig.Default;
            return;
        }
        int guideLine = config.GuideLine > 0 ? config.GuideLine : DefaultGuideLine;
        int baseRising = config.BaseRisingValue > 0 ? config.BaseRisingValue : DefaultBaseRisingValue;
        var partyRates = config.PartyRates.IsDefaultOrEmpty ? LocalMistHellpartyConfig.Default.PartyRates : config.PartyRates;
        var dailyRates = config.DailyRates.IsDefaultOrEmpty ? LocalMistHellpartyConfig.Default.DailyRates : config.DailyRates;
        byte dailyLimit = config.DailyRewardLimit > 0 ? config.DailyRewardLimit : DefaultDailyRewardLimit;
        _config = new LocalMistHellpartyConfig(guideLine, baseRising, partyRates, dailyRates, dailyLimit);
    }

    public static bool IsMistDungeon(uint dungeonId)
        => dungeonId is WhiteCloudLighthouseDungeonId
            or FallingRainWaterfallDungeonId
            or IllusionDuskyIslandDungeonId
            or MistPlateauDungeonId
            or BattleBicornDungeonId
            or SnakeTreeDungeonId;

    public static bool IsMistAnomalyDropDummyCode(uint monsterCode)
        => monsterCode is DropDummyCodePrimary or DropDummyCodeSecondary;

    public static bool IsMistAnomalyDropDummy(LocalDungeonDefinition? definition, LocalDungeonMonster monster)
        => definition is { MistAnomalyActive: true }
            && IsMistDungeon(definition.Id)
            && IsMistAnomalyDropDummyCode(monster.Code)
            && monster is { HellPhase: 2, Dummy: false, AiScriptIndex: null };

    public static long CurrentDay(DateTimeOffset now)
        => LocalOculusEntryRules.Periods(now).Day;

    public static LocalMistHellpartyState Normalize(
        LocalMistHellpartyState? state,
        long day,
        LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        if (state is null || state.Day != day)
            return new LocalMistHellpartyState(day, 0, 0);
        int gauge = Math.Clamp(state.Gauge, 0, cfg.GuideLine);
        byte used = Math.Min(state.UsedRewards, cfg.DailyRewardLimit);
        return gauge == state.Gauge && used == state.UsedRewards
            ? state
            : new LocalMistHellpartyState(day, gauge, used);
    }

    public static double DailyRateForDay(long day, LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        var rates = cfg.DailyRates.IsDefaultOrEmpty ? LocalMistHellpartyConfig.Default.DailyRates : cfg.DailyRates;
        ulong hash = unchecked((ulong)day * 0x9E3779B97F4A7C15UL);
        hash ^= hash >> 30;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        return rates[(int)(hash % (ulong)rates.Length)];
    }

    public static double PartyRateForSize(int partySize, LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        var rates = cfg.PartyRates.IsDefaultOrEmpty ? LocalMistHellpartyConfig.Default.PartyRates : cfg.PartyRates;
        int idx = Math.Clamp(partySize, 1, rates.Length) - 1;
        return rates[idx];
    }

    public static int ComputeGain(long day, int partySize, LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        double raw = cfg.BaseRisingValue * DailyRateForDay(day, cfg) * PartyRateForSize(partySize, cfg);
        return Math.Max(1, (int)Math.Round(raw, MidpointRounding.AwayFromZero));
    }

    public static bool HasRemainingRewards(
        LocalMistHellpartyState? state,
        long day,
        LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        var norm = Normalize(state, day, cfg);
        return norm.UsedRewards < cfg.DailyRewardLimit;
    }

    /// <summary>
    /// 判定单人或队伍是否满足迷雾异常触发条件：
    /// 1) 队员平均注视度 >= GuideLine（对齐客户端 0x4b82d0）；
    /// 2) 至少有一名成员当日剩余奖励次数 > 0（单人时即本人次数 > 0）。
    /// </summary>
    public static bool IsActivated(
        IReadOnlyList<LocalMistHellpartyState> memberStates,
        long day,
        LocalMistHellpartyConfig? config = null)
    {
        if (memberStates is null || memberStates.Count == 0)
            return false;
        var cfg = config ?? _config;
        long totalGauge = 0;
        bool anyHasRewards = false;
        for (int i = 0; i < memberStates.Count; i++)
        {
            var norm = Normalize(memberStates[i], day, cfg);
            totalGauge += norm.Gauge;
            if (norm.UsedRewards < cfg.DailyRewardLimit)
                anyHasRewards = true;
        }
        if (!anyHasRewards)
            return false;
        int avgGauge = (int)(totalGauge / memberStates.Count);
        return avgGauge >= cfg.GuideLine;
    }

    /// <summary>
    /// 普通白海地下城通关后累加账号注视度（上限 GuideLine=100）。
    /// </summary>
    public static LocalMistHellpartyState AdvanceOnNormalClear(
        LocalMistHellpartyState? state,
        long day,
        int partySize,
        LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        var norm = Normalize(state, day, cfg);
        int gain = ComputeGain(day, partySize, cfg);
        int nextGauge = Math.Min(cfg.GuideLine, norm.Gauge + gain);
        return norm with { Gauge = nextGauge };
    }

    /// <summary>
    /// 进入迷雾异常地下城时消耗注视度并记录当日奖励次数 +1（上限 DailyRewardLimit）。
    /// 若该账号当日已用满奖励次数（仅在组队被带入时可能出现），则不超额递增次数。
    /// </summary>
    public static LocalMistHellpartyState ConsumeOnAnomalyEnter(
        LocalMistHellpartyState? state,
        long day,
        LocalMistHellpartyConfig? config = null)
    {
        var cfg = config ?? _config;
        var norm = Normalize(state, day, cfg);
        if (norm.UsedRewards >= cfg.DailyRewardLimit)
            return norm.Gauge >= cfg.GuideLine ? norm with { Gauge = 0 } : norm;
        return new LocalMistHellpartyState(day, 0, (byte)(norm.UsedRewards + 1));
    }

    public static async Task<LocalMistHellpartyState> ReadAccountStateAsync(
        IClient110AdvancedDungeonStore? store,
        string account,
        DateTimeOffset now,
        CancellationToken token = default)
    {
        long day = CurrentDay(now);
        if (string.IsNullOrWhiteSpace(account))
            return new LocalMistHellpartyState(day, 0, 0);
        if (store is null)
            return Normalize(FallbackStates.GetValueOrDefault(account), day);
        var weekly = await store.ReadWeeklyAsync(account, token);
        return Normalize(weekly.MistHellparty, day);
    }

    public static async Task<LocalMistHellpartyState> AdvanceAccountOnClearAsync(
        IClient110AdvancedDungeonStore? store,
        string account,
        DateTimeOffset now,
        int partySize,
        CancellationToken token = default)
    {
        long day = CurrentDay(now);
        if (string.IsNullOrWhiteSpace(account))
            return new LocalMistHellpartyState(day, 0, 0);
        if (store is null)
        {
            return FallbackStates.AddOrUpdate(
                account,
                _ => AdvanceOnNormalClear(null, day, partySize),
                (_, prev) => AdvanceOnNormalClear(prev, day, partySize));
        }
        var updated = await store.MutateWeeklyAsync(
            account,
            weekly => weekly with { MistHellparty = AdvanceOnNormalClear(weekly.MistHellparty, day, partySize) },
            token);
        return Normalize(updated.MistHellparty, day);
    }

    public static async Task<LocalMistHellpartyState> ConsumeAccountOnAnomalyEnterAsync(
        IClient110AdvancedDungeonStore? store,
        string account,
        DateTimeOffset now,
        CancellationToken token = default)
    {
        long day = CurrentDay(now);
        if (string.IsNullOrWhiteSpace(account))
            return new LocalMistHellpartyState(day, 0, 0);
        if (store is null)
        {
            return FallbackStates.AddOrUpdate(
                account,
                _ => ConsumeOnAnomalyEnter(null, day),
                (_, prev) => ConsumeOnAnomalyEnter(prev, day));
        }
        var updated = await store.MutateWeeklyAsync(
            account,
            weekly => weekly with { MistHellparty = ConsumeOnAnomalyEnter(weekly.MistHellparty, day) },
            token);
        return Normalize(updated.MistHellparty, day);
    }

    public static void ClearFallbackCacheForTests()
        => FallbackStates.Clear();
}
