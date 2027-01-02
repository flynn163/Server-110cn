using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// 110CN 高级地下城单角色单周计数记录（按周四 06:00 周窗口自动切周重置）。
/// </summary>
public sealed record Client110AdvancedDungeonUsageEntry(
    byte EntryUsed = 0,
    byte RewardUsed = 0);

/// <summary>
/// 110CN 高级地下城账号级周次数持久化快照。
/// 外层 Key 为角色 ID，内层 Key 为统计桶副本 ID（如白云溪谷/索利达里斯共享桶 100003312）。
/// </summary>
public sealed record Client110AdvancedDungeonWeeklyState(
    long Week,
    ImmutableDictionary<ushort, ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>> ByCharacter,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    LocalMistHellpartyState? MistHellparty = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ImmutableDictionary<ushort, LocalHarlemAssaultDailyState>? HarlemAssault = null)
{
    public static Client110AdvancedDungeonWeeklyState Empty { get; } = new(
        0,
        ImmutableDictionary<ushort, ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>>.Empty);
}

/// <summary>
/// 110CN 高级地下城周次数配额与校验规则（全量对齐 PVF etc/dungeonspecialreward.etc &amp; dungeonincountinfo.etc）。
/// </summary>
public static class Client110AdvancedDungeonWeeklyRules
{
    public const uint DcodDungeonId = 100002627u;
    public const uint MeisterPhase1DungeonId = 400001561u;
    public const uint MeisterPhase2DungeonId = 400001392u;
    public const uint NoblesseSemiDungeonId = 100003315u;
    public const uint NoblesseBoardFinalDungeonId = 400001978u;
    public const uint WhiteCloudValleyDungeonId = 100003312u;
    public const uint SolidarisDungeonId = 100003318u;
    public const uint GaeBolgF1DungeonId = 100003322u;
    public const uint GaeBolgF4DungeonId = 100003325u;
    public const uint UnknownForestNormalDungeonId = 100003392u;
    public const uint UnknownForestEvilDungeonId = 100003393u;
    // 110CN 军团本与巴卡尔终局内容每周次数持久化桶（独立于 AllSpecs，不改变 N537/N1734 高级本下发行）。
    public const uint IspinsBucketDungeonId = 100002801u;
    public const uint CloisterBucketDungeonId = 100003041u;
    public const uint DuskyIslandBucketDungeonId = 100003381u;
    public const uint PreBakalBucketDungeonId = 100002960u;
    public const uint BakalRaidBucketDungeonId = 100003001u;

    public readonly record struct QuotaSpec(
        uint DisplayDungeonId,
        uint BucketDungeonId,
        byte DailyMax,
        byte WeeklyEntryMax,
        byte WeeklyRewardMax);

    /// <summary>
    /// 客户端 N537 / N1734 下发顺序与每周配额定义：
    /// - 盖波加：每周入场 3 次、每周奖励 1 次；
    /// - 寂静城 / 机械七战神 / 贵族机要：暮色：每周 6 次；
    /// - 贵族机要（原版 4 角色棋盘）：每周 2 次；
    /// - 白云溪谷 &amp; 索利达里斯：共享每周 2 次（共享桶 100003312）；
    /// - 未知之森（未知之林 / 隐秘之林）：共享每周 99 次（共享桶 100003392）。
    /// </summary>
    public static readonly ImmutableArray<QuotaSpec> AllSpecs =
    [
        new(GaeBolgF1DungeonId, GaeBolgF1DungeonId, 3, 3, 1),
        new(GaeBolgF4DungeonId, GaeBolgF1DungeonId, 3, 3, 1),
        new(DcodDungeonId, DcodDungeonId, 6, 6, 6),
        new(MeisterPhase1DungeonId, MeisterPhase1DungeonId, 6, 6, 6),
        new(NoblesseSemiDungeonId, NoblesseSemiDungeonId, 6, 6, 6),
        new(NoblesseBoardFinalDungeonId, NoblesseBoardFinalDungeonId, 2, 2, 2),
        new(WhiteCloudValleyDungeonId, WhiteCloudValleyDungeonId, 2, 2, 2),
        new(SolidarisDungeonId, WhiteCloudValleyDungeonId, 2, 2, 2),
        new(UnknownForestNormalDungeonId, UnknownForestNormalDungeonId, 99, 99, 99),
        new(UnknownForestEvilDungeonId, UnknownForestNormalDungeonId, 99, 99, 99)
    ];

    public static readonly ImmutableArray<QuotaSpec> EndgameSpecs =
    [
        new(IspinsBucketDungeonId, IspinsBucketDungeonId, 3, 3, 1),
        new(CloisterBucketDungeonId, CloisterBucketDungeonId, 3, 3, 1),
        new(DuskyIslandBucketDungeonId, DuskyIslandBucketDungeonId, 3, 3, 1),
        new(PreBakalBucketDungeonId, PreBakalBucketDungeonId, 3, 3, 1),
        new(BakalRaidBucketDungeonId, BakalRaidBucketDungeonId, 3, 3, 1)
    ];

    public static long CurrentWeek(DateTimeOffset now) => LocalOculusEntryRules.Periods(now).Week;

    public static uint ResolveBucket(uint dungeonId) => dungeonId switch
    {
        MeisterPhase1DungeonId or MeisterPhase2DungeonId => MeisterPhase1DungeonId,
        DcodDungeonId => DcodDungeonId,
        NoblesseSemiDungeonId => NoblesseSemiDungeonId,
        >= 400001974u and <= 400002065u => NoblesseBoardFinalDungeonId,
        WhiteCloudValleyDungeonId or SolidarisDungeonId => WhiteCloudValleyDungeonId,
        100003321u or 100003322u or 100003323u or 100003324u or 100003325u or 100003420u => GaeBolgF1DungeonId,
        UnknownForestNormalDungeonId or UnknownForestEvilDungeonId => UnknownForestNormalDungeonId,
        IspinsBucketDungeonId => IspinsBucketDungeonId,
        CloisterBucketDungeonId => CloisterBucketDungeonId,
        DuskyIslandBucketDungeonId => DuskyIslandBucketDungeonId,
        PreBakalBucketDungeonId => PreBakalBucketDungeonId,
        BakalRaidBucketDungeonId => BakalRaidBucketDungeonId,
        _ => 0u
    };

    public static bool TryGetSpec(uint dungeonId, out QuotaSpec spec)
    {
        uint bucket = ResolveBucket(dungeonId);
        if (bucket != 0)
        {
            foreach (var candidate in AllSpecs)
            {
                if (candidate.BucketDungeonId == bucket)
                {
                    spec = candidate;
                    return true;
                }
            }
            foreach (var candidate in EndgameSpecs)
            {
                if (candidate.BucketDungeonId == bucket)
                {
                    spec = candidate;
                    return true;
                }
            }
        }
        spec = default;
        return false;
    }

    public static Client110AdvancedDungeonWeeklyState NormalizeForWeek(Client110AdvancedDungeonWeeklyState? state, long week)
    {
        if (state is null || state.ByCharacter is null)
            return new Client110AdvancedDungeonWeeklyState(
                week,
                ImmutableDictionary<ushort, ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>>.Empty,
                state?.MistHellparty);
        if (state.Week != week)
            return new Client110AdvancedDungeonWeeklyState(
                week,
                ImmutableDictionary<ushort, ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>>.Empty,
                state.MistHellparty);
        return state;
    }

    public static Client110AdvancedDungeonUsageEntry ReadUsage(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId)
    {
        uint bucket = ResolveBucket(dungeonId);
        if (bucket == 0 || state is null || state.Week != week || state.ByCharacter is null)
            return new Client110AdvancedDungeonUsageEntry();
        if (state.ByCharacter.TryGetValue(characterId, out var charMap)
            && charMap is not null
            && charMap.TryGetValue(bucket, out var entry))
        {
            return entry;
        }
        return new Client110AdvancedDungeonUsageEntry();
    }

    public static (byte DailyRemaining, byte WeeklyRemaining, byte RewardRemaining) ComputeRemaining(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId)
    {
        if (!TryGetSpec(dungeonId, out var spec))
            return (0, 0, 0);
        var usage = ReadUsage(state, week, characterId, dungeonId);
        byte entryRem = usage.EntryUsed >= spec.WeeklyEntryMax
            ? (byte)0
            : (byte)(spec.WeeklyEntryMax - usage.EntryUsed);
        byte rewardRem = usage.RewardUsed >= spec.WeeklyRewardMax
            ? (byte)0
            : (byte)(spec.WeeklyRewardMax - usage.RewardUsed);
        byte dailyRem = Math.Min(spec.DailyMax, entryRem);
        return (dailyRem, entryRem, rewardRem);
    }

    public static bool HasEntryRemaining(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId)
        => ComputeRemaining(state, week, characterId, dungeonId).WeeklyRemaining > 0;

    public static bool HasRewardRemaining(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId)
        => ComputeRemaining(state, week, characterId, dungeonId).RewardRemaining > 0;

    public static Client110AdvancedDungeonWeeklyState RecordEntry(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId)
    {
        if (!TryGetSpec(dungeonId, out var spec) || characterId == 0)
            return NormalizeForWeek(state, week);
        var normalized = NormalizeForWeek(state, week);
        var charMap = normalized.ByCharacter.TryGetValue(characterId, out var existing) && existing is not null
            ? existing
            : ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>.Empty;
        var current = charMap.TryGetValue(spec.BucketDungeonId, out var entry) ? entry : new Client110AdvancedDungeonUsageEntry();
        byte nextEntry = current.EntryUsed < spec.WeeklyEntryMax ? (byte)(current.EntryUsed + 1) : spec.WeeklyEntryMax;
        var updated = current with { EntryUsed = nextEntry };
        return normalized with { ByCharacter = normalized.ByCharacter.SetItem(characterId, charMap.SetItem(spec.BucketDungeonId, updated)) };
    }

    public static Client110AdvancedDungeonWeeklyState RecordClearReward(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId,
        uint dungeonId,
        bool alsoEnsureEntryCounted = true)
    {
        if (!TryGetSpec(dungeonId, out var spec) || characterId == 0)
            return NormalizeForWeek(state, week);
        var normalized = NormalizeForWeek(state, week);
        var charMap = normalized.ByCharacter.TryGetValue(characterId, out var existing) && existing is not null
            ? existing
            : ImmutableDictionary<uint, Client110AdvancedDungeonUsageEntry>.Empty;
        var current = charMap.TryGetValue(spec.BucketDungeonId, out var entry) ? entry : new Client110AdvancedDungeonUsageEntry();
        byte nextReward = current.RewardUsed < spec.WeeklyRewardMax ? (byte)(current.RewardUsed + 1) : spec.WeeklyRewardMax;
        byte nextEntry = current.EntryUsed;
        if (alsoEnsureEntryCounted && nextEntry < nextReward)
            nextEntry = Math.Min(spec.WeeklyEntryMax, nextReward);
        var updated = current with { EntryUsed = nextEntry, RewardUsed = nextReward };
        return normalized with { ByCharacter = normalized.ByCharacter.SetItem(characterId, charMap.SetItem(spec.BucketDungeonId, updated)) };
    }

    public static ImmutableArray<(uint DungeonId, byte DailyRemaining, byte WeeklyRemaining, byte RewardRemaining)> ProjectAllCounts(
        Client110AdvancedDungeonWeeklyState? state,
        long week,
        ushort characterId)
    {
        var builder = ImmutableArray.CreateBuilder<(uint, byte, byte, byte)>(AllSpecs.Length);
        foreach (var spec in AllSpecs)
        {
            var (daily, weekly, reward) = ComputeRemaining(state, week, characterId, spec.DisplayDungeonId);
            builder.Add((spec.DisplayDungeonId, daily, weekly, reward));
        }
        return builder.MoveToImmutable();
    }
}

/// <summary>
/// 贵族机要（原版 4 角色棋盘）单条持久化战利品记录。
/// </summary>
public sealed record Client110NoblessePersistedLoot(
    uint ItemId,
    uint Count,
    byte[] Wire188);

public sealed record Client110NoblessePersistedTeam(
    int Index,
    int[] MemberCharacNos);

public sealed record Client110NoblessePersistedRewardSlot(
    int CharacNo,
    byte RewardSlotCount);

public sealed record Client110NoblessePersistedArea(
    uint Index,
    uint EventType,
    uint EventId,
    uint DungeonId,
    byte IsCleared,
    byte HiddenFlag,
    byte ClearStage);

public sealed record Client110NoblessePersistedMember(
    int CharacNo,
    uint CurHp,
    uint MaxHp,
    uint CurMp,
    uint MaxMp);

/// <summary>
/// 贵族机要（原版 4 角色棋盘）账号级持久化状态（覆盖编队、进行中棋盘、成员血蓝/Buff、战利品与分配槽）。
/// </summary>
public sealed record Client110NoblessePersistedState
{
    public static Client110NoblessePersistedState Empty { get; } = new();

    public uint ActiveCharacterId { get; init; }
    public int SelectedTeamIndex { get; init; }
    public ImmutableArray<Client110NoblessePersistedTeam> Teams { get; init; } = [];
    public ImmutableArray<Client110NoblessePersistedRewardSlot> RewardSlots { get; init; } = [];
    public ImmutableArray<Client110NoblessePersistedLoot> LootItems { get; init; } = [];
    public byte RoomState { get; init; } = 4;
    public int Difficulty { get; init; }
    public int StateTimestamp { get; init; }
    public uint CurrentAreaIndex { get; init; }
    public bool BoardInitialized { get; init; }
    public ImmutableArray<Client110NoblessePersistedArea> Areas { get; init; } = [];
    public ImmutableArray<Client110NoblessePersistedMember> Members { get; init; } = [];
    public ImmutableArray<uint> Buffs { get; init; } = [];
    public int ActiveMemberIndex { get; init; }
    public uint ActiveDungeonId { get; init; }
    public bool LastRunSucceeded { get; init; }
    public bool UsedEnhancedTicket { get; init; }
    public int RunCounter { get; init; }
    public int RewardDeliverySequence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid RewardRunId { get; init; }
    public bool WeeklyEntryCounted { get; init; }

    [JsonIgnore]
    public bool HasSavedData => BoardInitialized || LootItems.Length > 0 || Teams.Length > 0 || RunCounter > 0;
}

/// <summary>
/// 艾尔文泪湖（Elvenmere, Gate 163 / Dungeon 100003126）账号级持久化进度：
/// - 每周进度（WeekKey、StartFloor、WeeklyClearFloor、WeeklyRewards[100]）按国服周四 06:00 (UTC+8) 自动重置；
/// - 赛季奖励位图（SeasonRewards[100]，5~100 层共 20 档）跨周永久保留。
/// </summary>
public sealed record Client110ElvenmerePersistedState
{
    private static readonly ImmutableArray<byte> ZeroBitmap = ImmutableArray.Create(new byte[100]);

    public static Client110ElvenmerePersistedState Empty { get; } = new();

    public int WeekKey { get; init; }
    public byte StartFloor { get; init; }
    public byte WeeklyClearFloor { get; init; }
    public ImmutableArray<byte> WeeklyRewards { get; init; } = [];
    public ImmutableArray<byte> SeasonRewards { get; init; } = [];

    public Client110ElvenmerePersistedState NormalizeForWeek(int currentWeekKey)
    {
        var season = NormalizeBitmap(SeasonRewards);
        if (WeekKey != currentWeekKey)
        {
            return new Client110ElvenmerePersistedState
            {
                WeekKey = currentWeekKey,
                StartFloor = 0,
                WeeklyClearFloor = 0,
                WeeklyRewards = ZeroBitmap,
                SeasonRewards = season
            };
        }

        return this with
        {
            StartFloor = Math.Min(StartFloor, (byte)100),
            WeeklyClearFloor = Math.Min(WeeklyClearFloor, (byte)100),
            WeeklyRewards = NormalizeBitmap(WeeklyRewards),
            SeasonRewards = season
        };
    }

    private static ImmutableArray<byte> NormalizeBitmap(ImmutableArray<byte> raw)
    {
        if (!raw.IsDefault && raw.Length == 100)
            return raw;
        byte[] buf = new byte[100];
        if (!raw.IsDefault && raw.Length > 0)
            raw.AsSpan(0, Math.Min(raw.Length, 100)).CopyTo(buf);
        return ImmutableArray.Create(buf);
    }
}

/// <summary>
/// 110CN 高级地下城周次数、贵族机要原版棋盘、艾尔文泪湖进度持久化及同账号副角色资产/发邮存储接口。
/// </summary>
public interface IClient110AdvancedDungeonStore
{
    Task<Client110AdvancedDungeonWeeklyState> ReadWeeklyAsync(string account, CancellationToken token);

    Task<Client110AdvancedDungeonWeeklyState> MutateWeeklyAsync(
        string account,
        Func<Client110AdvancedDungeonWeeklyState, Client110AdvancedDungeonWeeklyState> mutate,
        CancellationToken token);

    Task<Client110NoblessePersistedState> ReadNoblesseAsync(string account, CancellationToken token);

    Task<Client110NoblessePersistedState> MutateNoblesseAsync(
        string account,
        Func<Client110NoblessePersistedState, Client110NoblessePersistedState> mutate,
        CancellationToken token);

    Task<Client110ElvenmerePersistedState> ReadElvenmereAsync(string account, CancellationToken token);

    Task<Client110ElvenmerePersistedState> MutateElvenmereAsync(
        string account,
        Func<Client110ElvenmerePersistedState, Client110ElvenmerePersistedState> mutate,
        CancellationToken token);

    /// <summary>读取同账号下指定角色（含离线副角色）的资产快照，用于贵族机要 C2006 展示副角色装备。</summary>
    Task<LocalAssetsSnapshot?> ReadAccountCharacterAssetsAsync(string account, ushort characterId, CancellationToken token);

    /// <summary>同一事务投递全部角色的奖励，消费本局棋盘并登记结算次数。</summary>
    ValueTask<IPreparedLocalAssetsWrite> PrepareNoblesseRewardsAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot assets, Client110NoblesseDistribution distribution, CancellationToken token);
}

/// <summary>
/// 纯内存实现（供无 MySQL 的单元测试或宿主降级模式使用）。
/// </summary>
public sealed class InMemoryClient110AdvancedDungeonStore : IClient110AdvancedDungeonStore
{
    private readonly ConcurrentDictionary<string, Client110AdvancedDungeonWeeklyState> _weekly = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Client110NoblessePersistedState> _noblesse = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Client110ElvenmerePersistedState> _elvenmere = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Account, ushort CharacterId), LocalAssetsSnapshot> _characterAssets = new();
    private readonly ConcurrentDictionary<(string Account, ushort CharacterId), List<(string DeliveryKey, LocalSystemMailDraft Draft)>> _deliveredMails = new();
    private readonly object _gate = new();

    public void SeedCharacterAssets(string account, ushort characterId, LocalAssetsSnapshot assets)
        => _characterAssets[(account, characterId)] = assets;

    public IReadOnlyList<(string DeliveryKey, LocalSystemMailDraft Draft)> ReadDeliveredMails(string account, ushort characterId)
    {
        lock (_gate)
        {
            return _deliveredMails.TryGetValue((account, characterId), out var list)
                ? [..list]
                : [];
        }
    }

    public Task<Client110AdvancedDungeonWeeklyState> ReadWeeklyAsync(string account, CancellationToken token)
        => Task.FromResult(_weekly.TryGetValue(account, out var state) ? state : Client110AdvancedDungeonWeeklyState.Empty);

    public Task<Client110AdvancedDungeonWeeklyState> MutateWeeklyAsync(
        string account,
        Func<Client110AdvancedDungeonWeeklyState, Client110AdvancedDungeonWeeklyState> mutate,
        CancellationToken token)
    {
        lock (_gate)
        {
            var prev = _weekly.TryGetValue(account, out var state) ? state : Client110AdvancedDungeonWeeklyState.Empty;
            var next = mutate(prev);
            _weekly[account] = next;
            return Task.FromResult(next);
        }
    }

    public Task<Client110NoblessePersistedState> ReadNoblesseAsync(string account, CancellationToken token)
        => Task.FromResult(_noblesse.TryGetValue(account, out var state) ? state : Client110NoblessePersistedState.Empty);

    public Task<Client110NoblessePersistedState> MutateNoblesseAsync(
        string account,
        Func<Client110NoblessePersistedState, Client110NoblessePersistedState> mutate,
        CancellationToken token)
    {
        lock (_gate)
        {
            var prev = _noblesse.TryGetValue(account, out var state) ? state : Client110NoblessePersistedState.Empty;
            var next = mutate(prev);
            _noblesse[account] = next;
            return Task.FromResult(next);
        }
    }

    public Task<Client110ElvenmerePersistedState> ReadElvenmereAsync(string account, CancellationToken token)
        => Task.FromResult(_elvenmere.TryGetValue(account, out var state) ? state : Client110ElvenmerePersistedState.Empty);

    public Task<Client110ElvenmerePersistedState> MutateElvenmereAsync(
        string account,
        Func<Client110ElvenmerePersistedState, Client110ElvenmerePersistedState> mutate,
        CancellationToken token)
    {
        lock (_gate)
        {
            var prev = _elvenmere.TryGetValue(account, out var state) ? state : Client110ElvenmerePersistedState.Empty;
            var next = mutate(prev);
            _elvenmere[account] = next;
            return Task.FromResult(next);
        }
    }

    public Task<LocalAssetsSnapshot?> ReadAccountCharacterAssetsAsync(string account, ushort characterId, CancellationToken token)
        => Task.FromResult(_characterAssets.TryGetValue((account, characterId), out var assets) ? assets : null);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareNoblesseRewardsAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot assets, Client110NoblesseDistribution distribution, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = account.Account;
        var saved = _noblesse.GetValueOrDefault(name) ?? Client110NoblessePersistedState.Empty;
        var next = account;
        var nextAssets = assets;
        foreach (var recipient in distribution.Plan(account, saved))
        {
            var changed = recipient with
            {
                Revision = checked(recipient.Revision + 1),
                Gameplay = recipient.Gameplay.MaterializePendingAssets(Guid.NewGuid)
            };
            next = next with
            {
                Characters = next.Characters.Select(c => c.Id == changed.Id ? changed : c).ToImmutableArray(),
                Selected = next.Selected?.Id == changed.Id ? changed : next.Selected
            };
            if (nextAssets.CharacterId == changed.Id)
                nextAssets = nextAssets with { Revision = changed.Revision };
        }
        LocalAssetsRules.Validate(nextAssets, next);
        var consumed = distribution.Consume(saved);
        return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new NoblesseWrite(next, nextAssets, () =>
        {
            lock (_gate)
            {
                if (!ReferenceEquals(saved, _noblesse.GetValueOrDefault(name)))
                    throw new LocalEntryPersistenceException("NoblesseBoardChanged", new LocalEntryLeaseException());
                _weekly[name] = distribution.RecordReward(_weekly.GetValueOrDefault(name));
                _noblesse[name] = consumed;
                foreach (var mail in distribution.Mails)
                {
                    string key = distribution.DeliveryKey(mail);
                    var recipient = next.Characters.Single(c => c.Id == mail.Recipient);
                    if (!recipient.Gameplay.Mailbox.DeliveryReceipts.ContainsKey(key)) continue;
                    var list = _deliveredMails.GetOrAdd((name, mail.Recipient), static _ => []);
                    if (!list.Any(item => item.DeliveryKey == key)) list.Add((key, mail.Draft));
                }
            }
        }));
    }

    private sealed class NoblesseWrite(LocalAccountSnapshot account, LocalAssetsSnapshot assets, Action commit)
        : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount => account;
        public LocalAssetsSnapshot ProposedAssets => assets;
        public void Commit() => commit();
        public void Dispose() { }
    }
}
