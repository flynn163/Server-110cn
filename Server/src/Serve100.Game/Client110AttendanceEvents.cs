using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record Client110EventRewardGrant(uint TemplateId, uint Count);

public sealed record Client110DailyAccumulateReward(int RequiredDays, Client110EventRewardGrant Reward);

public sealed record Client110DailyAttendanceConfig(
    bool AutoSendDailyReward,
    ImmutableArray<Client110EventRewardGrant> DailyRewards,
    ImmutableArray<Client110DailyAccumulateReward> AccumulateRewards)
{
    public int TotalDays => DailyRewards.IsDefaultOrEmpty ? 21 : DailyRewards.Length;
}

public sealed record Client110HoneyTimeDailyTier(int DurationSeconds, Client110EventRewardGrant Reward);

public sealed record Client110HoneyTimePeriodTier(int RequiredDays, Client110EventRewardGrant Reward);

public sealed record Client110HoneyTimeConfig(
    ImmutableArray<Client110HoneyTimeDailyTier> DailyTiers,
    ImmutableArray<Client110HoneyTimePeriodTier> PeriodTiers);

public sealed record Client110WeeklyAccumulateReward(int RequiredWeeks, Client110EventRewardGrant Reward);

public sealed record Client110WeeklyAttendanceConfig(
    int DurationWeeks,
    int RequiredDungeonClears,
    int MinLevel,
    int MaxBonusCount,
    ImmutableArray<Client110EventRewardGrant> WeeklyRewards,
    ImmutableArray<Client110WeeklyAccumulateReward> TotalWeekRewards,
    Client110EventRewardGrant? SpecialReward);

public sealed record Client110PhaseCheckinConfig(
    string Title,
    ImmutableArray<Client110EventRewardGrant> DailyRewards,
    ImmutableArray<Client110DailyAccumulateReward> Milestones);

public sealed record Client110PhaseCheckinProgress(
    long LastAttendDay = 0,
    int AccumulatedDays = 0,
    uint MilestoneClaimedMask = 0)
{
    public static Client110PhaseCheckinProgress Empty { get; } = new();
}

public sealed record Client110AttendanceEventCatalogData(
    Client110DailyAttendanceConfig? Daily2370,
    Client110HoneyTimeConfig? HoneyTime313,
    Client110WeeklyAttendanceConfig? Weekly2208,
    ImmutableDictionary<uint, LocalItemTemplate> RewardTemplates)
{
    public const uint DefaultAccountCargoUpgradeVoucherId = 490714210u;
    public const uint DefaultFatigueMileage30ItemId = 490031252u;

    public static ImmutableHashSet<uint> DefaultAccountCargoUpgradeVouchers { get; } =
        ImmutableHashSet.Create(DefaultAccountCargoUpgradeVoucherId);

    public static ImmutableDictionary<uint, uint> DefaultFatigueMileageItems { get; } =
        ImmutableDictionary<uint, uint>.Empty.Add(DefaultFatigueMileage30ItemId, 30u);

    public ImmutableHashSet<uint> AccountCargoUpgradeVouchers { get; init; } = DefaultAccountCargoUpgradeVouchers;
    public ImmutableDictionary<uint, uint> FatigueMileageItems { get; init; } = DefaultFatigueMileageItems;
    public ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig> PhaseCheckins { get; init; } =
        ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig>.Empty;

    public static Client110AttendanceEventCatalogData Empty { get; } = new(
        null, null, null, ImmutableDictionary<uint, LocalItemTemplate>.Empty);

    public LocalItemTemplate? GetRewardTemplate(uint templateId)
        => RewardTemplates.GetValueOrDefault(templateId);

    public bool IsAccountCargoUpgradeVoucher(uint templateId)
        => (AccountCargoUpgradeVouchers ?? DefaultAccountCargoUpgradeVouchers).Contains(templateId);

    public uint GetFatigueMileageAmount(uint templateId)
        => (FatigueMileageItems ?? DefaultFatigueMileageItems).GetValueOrDefault(templateId);
}

public sealed record Client110DailyAttendance2370State(
    long LastAttendDay = 0,
    int AccumulatedDays = 0,
    uint AccumulateClaimedMask = 0)
{
    public static Client110DailyAttendance2370State Empty { get; } = new();
}

public sealed record Client110HoneyTime313State(
    long DayPeriod = 0,
    int DailyOnlineSeconds = 0,
    uint DailyClaimedMask = 0,
    int PeriodDays = 0,
    long LastPeriodCountDay = 0,
    uint PeriodClaimedMask = 0)
{
    public static Client110HoneyTime313State Empty { get; } = new();
}

public sealed record Client110WeeklyAttendance2208State(
    long SeasonStartWeekPeriod = 0,
    long CurrentWeekPeriod = 0,
    int DungeonClearCount = 0,
    bool AttendedThisWeek = false,
    int TotalAttendedWeeks = 0,
    int BonusUsedCount = 0,
    uint WeeklyClaimedMask = 0,
    uint TotalClaimedMask = 0,
    bool SpecialRewardClaimed = false,
    ImmutableArray<byte> AttendedWeekIndices = default)
{
    public static Client110WeeklyAttendance2208State Empty { get; } = new(AttendedWeekIndices: []);

    public Client110WeeklyAttendance2208State Normalize()
        => AttendedWeekIndices.IsDefault ? this with { AttendedWeekIndices = [] } : this;
}

public sealed record Client110BattlePassCommunityState(
    string Season = "",
    long LastGiveDay = 0,
    uint ReceivedCount = 0,
    byte MilestoneClaimedMask = 0)
{
    public static Client110BattlePassCommunityState Empty { get; } = new();
}

public sealed record Client110EventCenterState(
    ushort LastTabType = 0,
    ImmutableArray<uint> DismissedRedDots = default)
{
    public static Client110EventCenterState Empty { get; } = new(DismissedRedDots: []);

    public Client110EventCenterState Normalize()
        => DismissedRedDots.IsDefault ? this with { DismissedRedDots = [] } : this;
}

public sealed record Client110AttendanceEventsState(
    Client110DailyAttendance2370State Daily2370,
    Client110HoneyTime313State HoneyTime313,
    Client110WeeklyAttendance2208State Weekly2208,
    Client110BattlePassCommunityState BattlePassCommunity,
    Client110EventCenterState EventCenter,
    long OperationSequence = 0,
    ImmutableDictionary<string, uint>? CharacterFatigueMileage = null,
    ImmutableDictionary<string, Client110PhaseCheckinProgress>? PhaseCheckin = null)
{
    public static Client110AttendanceEventsState Empty { get; } = new(
        Client110DailyAttendance2370State.Empty,
        Client110HoneyTime313State.Empty,
        Client110WeeklyAttendance2208State.Empty,
        Client110BattlePassCommunityState.Empty,
        Client110EventCenterState.Empty,
        0,
        ImmutableDictionary<string, uint>.Empty,
        ImmutableDictionary<string, Client110PhaseCheckinProgress>.Empty);

    public Client110AttendanceEventsState Normalize() => new(
        Daily2370 ?? Client110DailyAttendance2370State.Empty,
        HoneyTime313 ?? Client110HoneyTime313State.Empty,
        (Weekly2208 ?? Client110WeeklyAttendance2208State.Empty).Normalize(),
        BattlePassCommunity ?? Client110BattlePassCommunityState.Empty,
        (EventCenter ?? Client110EventCenterState.Empty).Normalize(),
        OperationSequence,
        CharacterFatigueMileage ?? ImmutableDictionary<string, uint>.Empty,
        PhaseCheckin ?? ImmutableDictionary<string, Client110PhaseCheckinProgress>.Empty);

    public uint GetCharacterFatigueMileage(ushort characterId)
        => (CharacterFatigueMileage ?? ImmutableDictionary<string, uint>.Empty)
            .GetValueOrDefault(characterId.ToString(CultureInfo.InvariantCulture));
}

public enum Client110AttendanceOperation : byte
{
    Sync = 0,
    Daily2370Claim = 1,
    HoneyTime313Sync = 2,
    HoneyTime313Claim = 3,
    Weekly2208DungeonClear = 4,
    Weekly2208Attend = 5,
    Weekly2208ClaimSpecial = 6,
    BattlePassCommunity = 7,
    BattlePassTicketActivate = 8,
    EventCenterAction = 9,
    AccountCargoVoucherUpgrade = 10,
    AddFatigueMileage = 11
}

public sealed record Client110AttendanceEventsCommand(
    ushort Sequence,
    Client110AttendanceOperation Operation,
    int Arg0 = 0,
    int Arg1 = 0,
    int AddOnlineSeconds = 0) : SessionCommand
{
    internal bool SettlesOnlineTime => Operation is Client110AttendanceOperation.Sync
        or Client110AttendanceOperation.HoneyTime313Sync or Client110AttendanceOperation.HoneyTime313Claim;
}

public sealed record Client110AttendanceEventsPlan(
    Client110AttendanceEventsCommand Request,
    Client110AttendanceEventsState Previous,
    Client110AttendanceEventsState Next,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    long AtSeconds,
    bool AssetsChanged,
    bool MailDelivered,
    bool BattlePassChanged,
    bool AccountCargoUpgraded = false,
    string? PhaseCheckinNotice = null);

// Advance the elapsed-time cursor in the same session publication as the accepted
// command. A rejected claim or rolled-back write must leave its interval pending.
public sealed record Client110AttendanceClock(Guid Owner, long Epoch, DateTimeOffset Through) : IModuleState
{
    public int Elapsed(LocalAccountSnapshot account, DateTimeOffset now)
        => account.OwnerGuid == Owner && account.Epoch == Epoch
            ? (int)Math.Clamp((now - Through).TotalSeconds, 0, 86400 * 2)
            : 0;
}

public sealed record Client110AttendanceEventsOutcome(
    bool Accepted,
    Client110AttendanceEventsState State,
    string? Reason = null,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null,
    bool AssetsChanged = false,
    bool MailDelivered = false,
    bool BattlePassChanged = false,
    bool AccountCargoUpgraded = false,
    uint CharacterFatigueMileage = 0,
    string? PhaseCheckinNotice = null) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    internal Client110AttendanceClock? Cursor { get; init; }
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            ImmutableArray<IModuleState> updates = Account is not null && Assets is not null
                && (AssetsChanged || MailDelivered || BattlePassChanged || AccountCargoUpgraded) ? [Account, Assets] : [];
            return Accepted && Cursor is not null ? updates.Add(Cursor) : updates;
        }
    }
}

public interface IClient110AttendanceEventsStore
{
    Task<Client110AttendanceEventsState?> ReadClient110AttendanceEventsAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareClient110AttendanceEventsAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        Client110AttendanceEventsPlan plan,
        CancellationToken token);
}

public static class Client110AttendanceEventsRules
{
    private const string MailSender = "系统活动";
    private const string DailyMailTitle = "神界见面礼每日签到奖励";
    private const string DailyMailBody = "您已完成神界见面礼每日签到，奖励已通过邮件发放，请及时查收。";
    private const string DailySundayBonusMailTitle = "神界见面礼星期日额外签到奖励";
    private const string DailySundayBonusMailBody = "星期日完成神界见面礼签到可额外签到1次，额外奖励已通过邮件发放，请及时查收。";
    private const string DailyFallbackMailBody = "由于您的背包空间不足，神界见面礼签到奖励已通过邮件发放，请及时查收。";
    private const string HoneyMailTitle = "累积在线得好礼奖励";
    private const string HoneyMailBody = "由于您的背包空间不足，累积在线得好礼奖励已通过邮件发放，请及时查收。";
    private const string WeeklyMailTitle = "每周签到奔跑活动奖励";
    private const string WeeklyMailBody = "由于您的背包空间不足，每周签到活动奖励已通过邮件发放，请及时查收。";

    private static readonly ImmutableArray<LocalBattlePassCommunityTakeReward> DefaultCommunityTakeRewards =
    [
        new(5, 20),
        new(10, 30),
        new(20, 40)
    ];

    public static long DayPeriod(DateTimeOffset now) => LocalBattlePassMissionRules.DailyPeriod(now);

    public static bool IsDailyAttendanceSunday(long dayPeriodSeconds)
        => DateTimeOffset.FromUnixTimeSeconds(dayPeriodSeconds).ToOffset(TimeSpan.FromHours(8)).DayOfWeek == DayOfWeek.Sunday;

    // 国服周四 06:00 (UTC+8) 重置周期
    public static long ThursdayWeekPeriod(DateTimeOffset now)
    {
        var daily = DateTimeOffset.FromUnixTimeSeconds(DayPeriod(now)).ToOffset(TimeSpan.FromHours(8));
        int offsetDays = ((int)daily.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        return daily.AddDays(-offsetDays).ToUnixTimeSeconds();
    }

    public static int CurrentWeekly2208Week(Client110WeeklyAttendance2208State state, Client110WeeklyAttendanceConfig? config, DateTimeOffset now)
    {
        int duration = Math.Clamp(config?.DurationWeeks ?? 7, 1, 7);
        long weekPeriod = ThursdayWeekPeriod(now);
        long start = state.SeasonStartWeekPeriod > 0 ? state.SeasonStartWeekPeriod : weekPeriod;
        if (weekPeriod <= start)
            return 1;
        long diffWeeks = (weekPeriod - start) / (7L * 86400L);
        return checked((int)(diffWeeks % duration) + 1);
    }

    public static Client110AttendanceEventsState NormalizeForTime(
        Client110AttendanceEventsState? raw,
        Client110AttendanceEventCatalogData catalog,
        LocalBattlePassDefinition? battlePass,
        DateTimeOffset now,
        int addOnlineSeconds = 0)
    {
        var state = (raw ?? Client110AttendanceEventsState.Empty).Normalize();
        long today = DayPeriod(now);
        long thisWeek = ThursdayWeekPeriod(now);
        int secondsToday = checked((int)(now.ToUnixTimeSeconds() - today));
        int clampedAddSec = Math.Clamp(addOnlineSeconds, 0, Math.Min(14400, secondsToday));

        // Split the interval at 06:00. Finish yesterday's cumulative day first,
        // without carrying its duration or claimed tiers into today's rewards.
        var honey = state.HoneyTime313;
        int fullDailySeconds = ComputeFullHoneyDailySeconds(catalog.HoneyTime313);
        if (honey.DayPeriod == today - 86400 && honey.LastPeriodCountDay != honey.DayPeriod
            && addOnlineSeconds > secondsToday && fullDailySeconds > 0
            && honey.DailyOnlineSeconds + Math.Min(14400, addOnlineSeconds - secondsToday) >= fullDailySeconds)
        {
            honey = honey with { PeriodDays = Math.Min(365, honey.PeriodDays + 1), LastPeriodCountDay = honey.DayPeriod };
        }
        if (honey.DayPeriod != today)
        {
            honey = honey with
            {
                DayPeriod = today,
                DailyOnlineSeconds = 0,
                DailyClaimedMask = 0
            };
        }
        if (clampedAddSec > 0)
        {
            int nextSec = Math.Min(86400, checked(honey.DailyOnlineSeconds + clampedAddSec));
            honey = honey with { DailyOnlineSeconds = nextSec };
        }
        if (fullDailySeconds > 0 && honey.DailyOnlineSeconds >= fullDailySeconds && honey.LastPeriodCountDay != today)
        {
            honey = honey with
            {
                PeriodDays = Math.Min(365, honey.PeriodDays + 1),
                LastPeriodCountDay = today
            };
        }

        // 2. Weekly 2208 跨周推进（7 周循环）
        var weekly = state.Weekly2208.Normalize();
        int durationWeeks = Math.Clamp(catalog.Weekly2208?.DurationWeeks ?? 7, 1, 7);
        if (weekly.SeasonStartWeekPeriod == 0)
        {
            weekly = weekly with
            {
                SeasonStartWeekPeriod = thisWeek,
                CurrentWeekPeriod = thisWeek
            };
        }
        else if (thisWeek > weekly.CurrentWeekPeriod)
        {
            long elapsedWeeks = (thisWeek - weekly.SeasonStartWeekPeriod) / (7L * 86400L);
            if (elapsedWeeks >= durationWeeks)
            {
                long newSeasonStart = weekly.SeasonStartWeekPeriod + (elapsedWeeks / durationWeeks) * durationWeeks * 7L * 86400L;
                weekly = Client110WeeklyAttendance2208State.Empty with
                {
                    SeasonStartWeekPeriod = newSeasonStart,
                    CurrentWeekPeriod = thisWeek
                };
            }
            else
            {
                weekly = weekly with
                {
                    CurrentWeekPeriod = thisWeek,
                    DungeonClearCount = 0,
                    AttendedThisWeek = false
                };
            }
        }

        // A pre-fix bonus could reserve a future week that was later marked
        // twice. Restore missing marks only, never change paid reward counters.
        if (weekly.TotalAttendedWeeks > weekly.AttendedWeekIndices.Length)
        {
            for (byte week = 1; week <= durationWeeks && weekly.AttendedWeekIndices.Length < weekly.TotalAttendedWeeks; week++)
                if (!weekly.AttendedWeekIndices.Contains(week))
                    weekly = weekly with
                    {
                        AttendedWeekIndices = weekly.AttendedWeekIndices.Add(week),
                        WeeklyClaimedMask = weekly.WeeklyClaimedMask | (1u << week)
                    };
        }

        // 3. BattlePass 社区助力跨赛季归一化
        var community = state.BattlePassCommunity;
        if (battlePass is not null && !string.Equals(community.Season, battlePass.ResourceHash, StringComparison.Ordinal))
        {
            community = new Client110BattlePassCommunityState(battlePass.ResourceHash, 0, 0, 0);
        }

        return state with
        {
            HoneyTime313 = honey,
            Weekly2208 = weekly,
            BattlePassCommunity = community
        };
    }

    public static bool HasClaimableHoneyTime(Client110HoneyTime313State honey, Client110HoneyTimeConfig cfg)
    {
        int cumulative = 0;
        for (int i = 0; i < cfg.DailyTiers.Length; i++)
        {
            cumulative += cfg.DailyTiers[i].DurationSeconds;
            if (honey.DailyOnlineSeconds >= cumulative && (honey.DailyClaimedMask & (1u << i)) == 0)
                return true;
        }
        for (int i = 0; i < cfg.PeriodTiers.Length; i++)
        {
            if (honey.PeriodDays >= cfg.PeriodTiers[i].RequiredDays && (honey.PeriodClaimedMask & (1u << i)) == 0)
                return true;
        }
        return false;
    }

    public static Client110AttendanceEventsPlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Client110AttendanceEventsState? previousRaw,
        Client110AttendanceEventsCommand request,
        Client110AttendanceEventCatalogData catalog,
        LocalBattlePassDefinition? battlePass,
        ILocalItemTemplates? fallbackTemplates,
        DateTimeOffset now,
        LocalAccountCargoDefinition? accountCargo = null)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("Attendance event requires a selected character");
        var previous = (previousRaw ?? Client110AttendanceEventsState.Empty).Normalize();
        var current = NormalizeForTime(previous, catalog, battlePass, now, request.AddOnlineSeconds);
        // A different activity can commit just after 06:00, before the owner has
        // submitted its pending online interval. Preserve the old day's counters.
        if (!request.SettlesOnlineTime)
            current = current with { HoneyTime313 = previous.HoneyTime313 };
        long today = DayPeriod(now);
        long nowSec = now.ToUnixTimeSeconds();
        long nextSeq = checked(current.OperationSequence + 1);

        var nextState = current;
        var nextCharacter = character;
        var nextAssets = before;
        bool assetsChanged = false;
        bool mailDelivered = false;
        bool battlePassChanged = false;
        bool accountCargoUpgraded = false;
        string? phaseCheckinNotice = null;

        var rewards = new List<(Client110EventRewardGrant Grant, string MailTitle, string MailBody, string KeySuffix, bool ForceMail)>();

        switch (request.Operation)
        {
            case Client110AttendanceOperation.Sync:
            case Client110AttendanceOperation.HoneyTime313Sync:
                if (request.Operation == Client110AttendanceOperation.Sync
                    && request.Arg0 == 1
                    && catalog.Daily2370 is { AutoSendDailyReward: true } autoDailyCfg
                    && !autoDailyCfg.DailyRewards.IsDefaultOrEmpty
                    && current.Daily2370.LastAttendDay != today)
                {
                    var daily = current.Daily2370;
                    int accDays = daily.AccumulatedDays;
                    uint accMask = daily.AccumulateClaimedMask;
                    int totalDays = autoDailyCfg.DailyRewards.Length;
                    int steps = IsDailyAttendanceSunday(today) ? 2 : 1;

                    // 若上一轮已全部签满，今日首签开启新一轮；同日周日额外第 2 签若已达本轮上限则停在末日，避免当日重置掩码
                    for (int step = 0; step < steps; step++)
                    {
                        if (accDays >= totalDays)
                        {
                            if (step > 0)
                                break;
                            accDays = 0;
                            accMask = 0;
                        }
                        int index = accDays;
                        var grant = autoDailyCfg.DailyRewards[index];
                        bool isSundayBonus = step > 0;
                        rewards.Add((
                            grant,
                            isSundayBonus ? DailySundayBonusMailTitle : DailyMailTitle,
                            isSundayBonus ? DailySundayBonusMailBody : DailyMailBody,
                            $"daily2370:auto:{today}:step:{step}:day:{index}",
                            true));
                        accDays = index + 1;
                    }

                    nextState = current with
                    {
                        Daily2370 = new Client110DailyAttendance2370State(today, accDays, accMask),
                        OperationSequence = nextSeq
                    };
                    break;
                }

                if (request.Operation == Client110AttendanceOperation.Sync
                    && request.Arg0 == 0
                    && request.Arg1 > 0
                    && Enum.IsDefined(typeof(LocalContentPhase), request.Arg1)
                    && catalog.PhaseCheckins is { Count: > 0 } phaseMap
                    && phaseMap.TryGetValue((LocalContentPhase)request.Arg1, out var phaseCfg)
                    && !phaseCfg.DailyRewards.IsDefaultOrEmpty)
                {
                    var activePhase = (LocalContentPhase)request.Arg1;
                    string phaseKey = activePhase.ToString();
                    var progressMap = current.PhaseCheckin ?? ImmutableDictionary<string, Client110PhaseCheckinProgress>.Empty;
                    var progress = progressMap.GetValueOrDefault(phaseKey) ?? Client110PhaseCheckinProgress.Empty;
                    if (progress.LastAttendDay != today)
                    {
                        int dayIndex = progress.AccumulatedDays % phaseCfg.DailyRewards.Length;
                        int newAccDays = progress.AccumulatedDays + 1;
                        uint newMilestoneMask = progress.MilestoneClaimedMask;
                        var dailyGrant = phaseCfg.DailyRewards[dayIndex];
                        rewards.Add((
                            dailyGrant,
                            $"{phaseCfg.Title}（第{newAccDays}天）",
                            $"您已完成【{LocalContentPhaseRules.DisplayName(activePhase)}】第 {newAccDays} 天每日签到，奖励已发送至邮箱，请及时查收。",
                            $"phase-checkin:{phaseKey}:day:{today}:acc:{newAccDays}",
                            true));

                        int milestoneCount = 0;
                        if (!phaseCfg.Milestones.IsDefaultOrEmpty)
                        {
                            for (int m = 0; m < phaseCfg.Milestones.Length && m < 32; m++)
                            {
                                var ms = phaseCfg.Milestones[m];
                                uint bit = 1u << m;
                                if ((newMilestoneMask & bit) == 0 && newAccDays >= ms.RequiredDays)
                                {
                                    newMilestoneMask |= bit;
                                    milestoneCount++;
                                    rewards.Add((
                                        ms.Reward,
                                        $"{phaseCfg.Title}累积{ms.RequiredDays}天奖励",
                                        $"恭喜您在【{LocalContentPhaseRules.DisplayName(activePhase)}】累计签到满 {ms.RequiredDays} 天，里程碑奖励已发送至邮箱！",
                                        $"phase-checkin:{phaseKey}:ms:{ms.RequiredDays}",
                                        true));
                                }
                            }
                        }

                        var updatedProgress = new Client110PhaseCheckinProgress(today, newAccDays, newMilestoneMask);
                        nextState = current with
                        {
                            PhaseCheckin = progressMap.SetItem(phaseKey, updatedProgress),
                            OperationSequence = nextSeq
                        };
                        phaseCheckinNotice = milestoneCount > 0
                            ? $"已完成【{LocalContentPhaseRules.DisplayName(activePhase)}】第 {newAccDays} 天签到并达成累积签到里程碑，奖励已通过邮件发放，请查收邮箱！"
                            : $"已完成【{LocalContentPhaseRules.DisplayName(activePhase)}】第 {newAccDays} 天签到，每日奖励已通过邮件发放，请查收邮箱！";
                        break;
                    }
                }

                if (SameState(previous, current))
                {
                    return new Client110AttendanceEventsPlan(
                        request, previous, previous, character, before, nowSec, false, false, false);
                }
                nextState = current with { OperationSequence = nextSeq };
                break;

            case Client110AttendanceOperation.Daily2370Claim:
            {
                var cfg = catalog.Daily2370 ?? throw new InvalidDataException("Daily attendance event 2370 is not configured");
                var daily = current.Daily2370;
                if (request.Arg0 == 0)
                {
                    if (daily.LastAttendDay == today)
                        throw new InvalidDataException("Today's daily attendance reward has already been claimed");
                    int index = daily.AccumulatedDays;
                    uint accMask = daily.AccumulateClaimedMask;
                    if (index >= cfg.DailyRewards.Length)
                    {
                        index = 0;
                        accMask = 0;
                    }
                    var grant = cfg.DailyRewards[index];
                    rewards.Add((grant, DailyMailTitle, DailyFallbackMailBody, $"daily2370:{today}:day:{index}", false));
                    nextState = current with
                    {
                        Daily2370 = new Client110DailyAttendance2370State(today, index + 1, accMask),
                        OperationSequence = nextSeq
                    };
                }
                else if (request.Arg0 == 1)
                {
                    int tierIndex = request.Arg1;
                    if (tierIndex < 0 || tierIndex >= cfg.AccumulateRewards.Length)
                        throw new InvalidDataException("Daily attendance accumulate reward index is out of range");
                    uint bit = 1u << tierIndex;
                    if ((daily.AccumulateClaimedMask & bit) != 0)
                        throw new InvalidDataException("Daily attendance accumulate reward has already been claimed");
                    var tier = cfg.AccumulateRewards[tierIndex];
                    if (daily.AccumulatedDays < tier.RequiredDays)
                        throw new InvalidDataException("Accumulated attendance days are insufficient");
                    rewards.Add((tier.Reward, DailyMailTitle, DailyFallbackMailBody, $"daily2370:acc:{nextSeq}:{tierIndex}", false));
                    nextState = current with
                    {
                        Daily2370 = daily with { AccumulateClaimedMask = daily.AccumulateClaimedMask | bit },
                        OperationSequence = nextSeq
                    };
                }
                else
                {
                    throw new InvalidDataException("Unsupported daily attendance action");
                }
                break;
            }

            case Client110AttendanceOperation.HoneyTime313Claim:
            {
                var cfg = catalog.HoneyTime313 ?? throw new InvalidDataException("HoneyTime event 313 is not configured");
                var honey = current.HoneyTime313;
                int subType = request.Arg0;
                int tierIndex = request.Arg1;
                if (subType is 1 or 5)
                {
                    if (tierIndex < 0 || tierIndex >= cfg.DailyTiers.Length)
                        throw new InvalidDataException("HoneyTime daily tier index is out of range");
                    uint bit = 1u << tierIndex;
                    if ((honey.DailyClaimedMask & bit) != 0)
                        throw new InvalidDataException("HoneyTime daily reward has already been claimed");
                    int requiredSec = CumulativeHoneyDailySeconds(cfg, tierIndex);
                    if (honey.DailyOnlineSeconds < requiredSec)
                        throw new InvalidDataException("HoneyTime daily online duration is insufficient");
                    rewards.Add((cfg.DailyTiers[tierIndex].Reward, HoneyMailTitle, HoneyMailBody, $"honey313:{today}:daily:{tierIndex}", false));
                    uint nextMask = honey.DailyClaimedMask | bit;
                    int nextPeriodDays = honey.PeriodDays;
                    long nextLastPeriodDay = honey.LastPeriodCountDay;
                    if (tierIndex == cfg.DailyTiers.Length - 1 && nextLastPeriodDay != today)
                    {
                        nextPeriodDays = Math.Min(365, nextPeriodDays + 1);
                        nextLastPeriodDay = today;
                    }
                    nextState = current with
                    {
                        HoneyTime313 = honey with
                        {
                            DailyClaimedMask = nextMask,
                            PeriodDays = nextPeriodDays,
                            LastPeriodCountDay = nextLastPeriodDay
                        },
                        OperationSequence = nextSeq
                    };
                }
                else if (subType == 2)
                {
                    if (tierIndex < 0 || tierIndex >= cfg.PeriodTiers.Length)
                        throw new InvalidDataException("HoneyTime period tier index is out of range");
                    uint bit = 1u << tierIndex;
                    if ((honey.PeriodClaimedMask & bit) != 0)
                        throw new InvalidDataException("HoneyTime period reward has already been claimed");
                    var tier = cfg.PeriodTiers[tierIndex];
                    if (honey.PeriodDays < tier.RequiredDays)
                        throw new InvalidDataException("HoneyTime accumulated days are insufficient");
                    rewards.Add((tier.Reward, HoneyMailTitle, HoneyMailBody, $"honey313:period:{nextSeq}:{tierIndex}", false));
                    nextState = current with
                    {
                        HoneyTime313 = honey with { PeriodClaimedMask = honey.PeriodClaimedMask | bit },
                        OperationSequence = nextSeq
                    };
                }
                else
                {
                    throw new InvalidDataException($"Unsupported HoneyTime subType '{subType}'");
                }
                break;
            }

            case Client110AttendanceOperation.Weekly2208DungeonClear:
            {
                var cfg = catalog.Weekly2208;
                if (cfg is null || character.Level < cfg.MinLevel)
                {
                    return new Client110AttendanceEventsPlan(
                        request, previous, previous, character, before, nowSec, false, false, false);
                }
                var w = current.Weekly2208.Normalize();
                int nextClears = Math.Min(999, w.DungeonClearCount + 1);
                nextState = current with
                {
                    Weekly2208 = w with { DungeonClearCount = nextClears },
                    OperationSequence = nextSeq
                };
                break;
            }

            case Client110AttendanceOperation.Weekly2208Attend:
            {
                var cfg = catalog.Weekly2208 ?? throw new InvalidDataException("Weekly attendance event 2208 is not configured");
                if (character.Level < cfg.MinLevel)
                    throw new InvalidDataException($"Weekly attendance requires level {cfg.MinLevel}");
                var w = current.Weekly2208.Normalize();
                int duration = Math.Clamp(cfg.DurationWeeks, 1, cfg.WeeklyRewards.Length);
                if (w.TotalAttendedWeeks >= duration)
                    throw new InvalidDataException("Weekly attendance has already completed all weeks");
                int reqClears = Math.Max(1, cfg.RequiredDungeonClears);
                int currentWeek = CurrentWeekly2208Week(w, cfg, now);
                bool isBonus = w.AttendedThisWeek;
                if (!isBonus)
                {
                    if (w.DungeonClearCount < reqClears)
                        throw new InvalidDataException("Weekly dungeon clear count is insufficient");
                }
                else
                {
                    if (w.BonusUsedCount >= cfg.MaxBonusCount)
                        throw new InvalidDataException("Weekly bonus attendance limit reached");
                    int needed = reqClears * (2 + w.BonusUsedCount);
                    if (w.DungeonClearCount < needed)
                        throw new InvalidDataException("Weekly bonus dungeon clear count is insufficient");
                }

                int rewardIndex = w.TotalAttendedWeeks;
                rewards.Add((cfg.WeeklyRewards[rewardIndex], WeeklyMailTitle, WeeklyMailBody, $"weekly2208:week:{nextSeq}:{rewardIndex + 1}", false));
                int nextTotal = w.TotalAttendedWeeks + 1;
                byte markWeek = isBonus || (w.WeeklyClaimedMask & (1u << currentWeek)) != 0
                    ? FindNextUnmarkedWeek(w.WeeklyClaimedMask, duration, currentWeek) : (byte)currentWeek;
                uint nextWeeklyMask = w.WeeklyClaimedMask | (1u << markWeek);
                var nextIndices = w.AttendedWeekIndices.Contains(markWeek)
                    ? w.AttendedWeekIndices
                    : w.AttendedWeekIndices.Add(markWeek);

                uint nextTotalMask = w.TotalClaimedMask;
                foreach (var acc in cfg.TotalWeekRewards)
                {
                    uint accBit = 1u << acc.RequiredWeeks;
                    if (nextTotal >= acc.RequiredWeeks && (nextTotalMask & accBit) == 0)
                    {
                        nextTotalMask |= accBit;
                        rewards.Add((acc.Reward, WeeklyMailTitle, WeeklyMailBody, $"weekly2208:total:{nextSeq}:{acc.RequiredWeeks}", false));
                    }
                }

                nextState = current with
                {
                    Weekly2208 = w with
                    {
                        AttendedThisWeek = true,
                        TotalAttendedWeeks = nextTotal,
                        BonusUsedCount = isBonus ? w.BonusUsedCount + 1 : w.BonusUsedCount,
                        WeeklyClaimedMask = nextWeeklyMask,
                        TotalClaimedMask = nextTotalMask,
                        AttendedWeekIndices = nextIndices
                    },
                    OperationSequence = nextSeq
                };
                break;
            }

            case Client110AttendanceOperation.Weekly2208ClaimSpecial:
            {
                var cfg = catalog.Weekly2208 ?? throw new InvalidDataException("Weekly attendance event 2208 is not configured");
                if (cfg.SpecialReward is not { } special)
                    throw new InvalidDataException("Weekly attendance special reward is absent");
                var w = current.Weekly2208.Normalize();
                if (w.SpecialRewardClaimed)
                    throw new InvalidDataException("Weekly attendance special reward has already been claimed");
                if (w.TotalAttendedWeeks < 1)
                    throw new InvalidDataException("Complete at least one weekly attendance first");
                rewards.Add((special, WeeklyMailTitle, WeeklyMailBody, $"weekly2208:special:{nextSeq}", false));
                nextState = current with
                {
                    Weekly2208 = w with { SpecialRewardClaimed = true },
                    OperationSequence = nextSeq
                };
                break;
            }

            case Client110AttendanceOperation.BattlePassCommunity:
            {
                var def = battlePass ?? throw new InvalidDataException("Battle Pass definition is unavailable");
                def.Schedule.RequireActive(now);
                byte mode = checked((byte)request.Arg0);
                byte aux = checked((byte)request.Arg1);
                var comm = current.BattlePassCommunity;
                if (mode == 2)
                {
                    if (SameState(previous, current))
                    {
                        return new Client110AttendanceEventsPlan(
                            request, previous, previous, character, before, nowSec, false, false, false);
                    }
                    nextState = current with { OperationSequence = nextSeq };
                    break;
                }
                if (mode == 0)
                {
                    if (comm.LastGiveDay == today)
                        throw new InvalidDataException("今日已赠送过战令好友助力");
                    int giveExp = def.CommunityGiveRewardExp > 0 ? def.CommunityGiveRewardExp : 10;
                    var updatedPass = LocalBattlePassMissionRules.AddExperience(before.Premium.BattlePass, def, giveExp);
                    nextAssets = before with { Premium = before.Premium with { BattlePass = updatedPass } };
                    battlePassChanged = true;
                    // 群服/单人友好策略：每日赠送助力同时累计自身被助力 +1，确保可稳定领取 5/10/20 档奖励。
                    nextState = current with
                    {
                        BattlePassCommunity = comm with
                        {
                            Season = def.ResourceHash,
                            LastGiveDay = today,
                            ReceivedCount = checked(comm.ReceivedCount + 1)
                        },
                        OperationSequence = nextSeq
                    };
                    break;
                }
                if (mode == 1)
                {
                    var takeRewards = def.CommunityTakeRewards.IsDefaultOrEmpty ? DefaultCommunityTakeRewards : def.CommunityTakeRewards;
                    if (aux >= takeRewards.Length || aux > 2)
                        throw new InvalidDataException("Invalid Battle Pass community milestone index");
                    byte bit = (byte)(1 << aux);
                    if ((comm.MilestoneClaimedMask & bit) != 0)
                        throw new InvalidDataException("该档位助力经验已领取");
                    var tier = takeRewards[aux];
                    if (comm.ReceivedCount < (uint)tier.Threshold)
                        throw new InvalidDataException($"累计被助力次数不足 {tier.Threshold} 次");
                    var updatedPass = LocalBattlePassMissionRules.AddExperience(before.Premium.BattlePass, def, tier.Experience);
                    nextAssets = before with { Premium = before.Premium with { BattlePass = updatedPass } };
                    battlePassChanged = true;
                    nextState = current with
                    {
                        BattlePassCommunity = comm with
                        {
                            Season = def.ResourceHash,
                            MilestoneClaimedMask = (byte)(comm.MilestoneClaimedMask | bit)
                        },
                        OperationSequence = nextSeq
                    };
                    break;
                }
                throw new InvalidDataException($"Unsupported Battle Pass community mode '{mode}'");
            }

            case Client110AttendanceOperation.BattlePassTicketActivate:
            {
                var def = battlePass ?? throw new InvalidDataException("Battle Pass definition is unavailable");
                def.Schedule.RequireActive(now);
                ushort slot = checked((ushort)request.Arg0);
                var source = LocalItemRules.All(before).SingleOrDefault(r => r.Location == 0 && r.Slot == slot && r.Count > 0)
                    ?? throw new InvalidDataException("Battle Pass activation voucher slot is empty");
                if (source.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(source, nowSec))
                    throw new InvalidDataException("Battle Pass activation voucher is locked or expired");
                bool isDeluxe = source.Template.TemplateId == def.Package;
                bool isCert = def.MatchesCertificate(source.Template.TemplateId);
                if (!isDeluxe && !isCert)
                    throw new InvalidDataException($"Item {source.Template.TemplateId} is not a valid Battle Pass activation voucher");

                var bound = LocalBattlePassRules.Bind(before.Premium.BattlePass, def);
                LocalBattlePassState upgraded;
                if (isDeluxe)
                {
                    int targetLevel = Math.Min(50, def.MaxLevel);
                    if (bound.Deluxe || bound.Level >= targetLevel)
                        throw new InvalidDataException("账号已拥有豪华通行证或等级已达上限");
                    upgraded = bound with { Deluxe = true, Level = targetLevel, Experience = 0 };
                }
                else
                {
                    if (bound.Advanced)
                        throw new InvalidDataException("账号已激活高级通行证");
                    upgraded = bound with { Certificate = true };
                }
                var receipt = new LocalRewardReceipt(
                    $"battle-pass-ticket:{source.InstanceId:N}:{checked(before.Revision + 1)}",
                    $"slot={slot},template={source.Template.TemplateId},deluxe={isDeluxe}",
                    $"advanced={upgraded.Advanced},level={upgraded.Level}");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [new(source.InstanceId, 1, source)], [], new(), receipt)
                    with { Premium = before.Premium with { BattlePass = upgraded } };
                assetsChanged = true;
                battlePassChanged = true;
                nextState = current with { OperationSequence = nextSeq };
                break;
            }

            case Client110AttendanceOperation.EventCenterAction:
            {
                var ec = current.EventCenter.Normalize();
                if (request.Arg0 == 0)
                {
                    ushort tab = request.Arg1 is >= 0 and < 4 ? (ushort)request.Arg1 : (ushort)0;
                    ec = ec with { LastTabType = tab };
                }
                else if (request.Arg0 == 2 && request.Arg1 > 0)
                {
                    uint eid = (uint)request.Arg1;
                    if (!ec.DismissedRedDots.Contains(eid))
                        ec = ec with { DismissedRedDots = ec.DismissedRedDots.Add(eid) };
                }
                nextState = current with { EventCenter = ec, OperationSequence = nextSeq };
                break;
            }

            case Client110AttendanceOperation.AccountCargoVoucherUpgrade:
            {
                var cargoDef = accountCargo ?? throw new InvalidDataException("账号金库升级配置不可用");
                if (before.AccountCargoCapacity == 0)
                    throw new InvalidDataException("请先开通账号金库后再使用账号金库升级工具");
                var nextStage = cargoDef.Stages.SingleOrDefault(s => s.Previous == before.AccountCargoCapacity)
                    ?? throw new InvalidDataException("账号金库已达到最高阶段，无法继续升级");
                ushort slot = checked((ushort)request.Arg0);
                var source = LocalItemRules.All(before).SingleOrDefault(r => r.Location == 0 && r.Slot == slot && r.Count > 0)
                    ?? throw new InvalidDataException("账号金库升级工具槽位为空");
                if (source.Template.Kind != LocalItemKind.Stackable
                    || source.Attributes.Locked
                    || LocalFixedExpirationPolicy.IsExpired(source, nowSec)
                    || !LocalItemQuickSlots.OpenInventory(source, before))
                    throw new InvalidDataException("账号金库升级工具状态无效或已锁定");
                if (!catalog.IsAccountCargoUpgradeVoucher(source.Template.TemplateId) && request.Arg1 != 1)
                    throw new InvalidDataException($"道具 {source.Template.TemplateId} 不是账号金库升级工具");
                if (character.Level < source.Template.MinimumLevel)
                    throw new InvalidDataException("角色等级不足，无法使用账号金库升级工具");

                nextAssets = LocalAssetMutations.PlanChange(account, before, [new(source.InstanceId, 1, source)], [], new())
                    with { AccountCargoCapacity = nextStage.Capacity };
                assetsChanged = true;
                accountCargoUpgraded = true;
                nextState = current with { OperationSequence = nextSeq };
                break;
            }

            case Client110AttendanceOperation.AddFatigueMileage:
            {
                ushort slot = checked((ushort)request.Arg0);
                var source = LocalItemRules.All(before).SingleOrDefault(r => r.Location == 0 && r.Slot == slot && r.Count > 0)
                    ?? throw new InvalidDataException("刷图点数道具槽位为空");
                if (source.Template.Kind != LocalItemKind.Stackable
                    || source.Attributes.Locked
                    || LocalFixedExpirationPolicy.IsExpired(source, nowSec)
                    || !LocalItemQuickSlots.OpenInventory(source, before))
                    throw new InvalidDataException("刷图点数道具状态无效或已锁定");
                uint points = catalog.GetFatigueMileageAmount(source.Template.TemplateId);
                if (points == 0 && request.Arg1 > 0)
                    points = (uint)request.Arg1;
                if (points == 0)
                    throw new InvalidDataException($"道具 {source.Template.TemplateId} 不是刷图点数道具");
                if (character.Level < source.Template.MinimumLevel)
                    throw new InvalidDataException($"需要达到 Lv.{source.Template.MinimumLevel} 才能使用该刷图点数道具");

                string charKey = character.Id.ToString(CultureInfo.InvariantCulture);
                var map = current.CharacterFatigueMileage ?? ImmutableDictionary<string, uint>.Empty;
                uint beforeMileage = map.GetValueOrDefault(charKey);
                uint afterMileage = beforeMileage > uint.MaxValue - points ? uint.MaxValue : beforeMileage + points;
                nextAssets = LocalAssetMutations.PlanChange(account, before, [new(source.InstanceId, 1, source)], [], new());
                assetsChanged = true;
                nextState = current with
                {
                    CharacterFatigueMileage = map.SetItem(charKey, afterMileage),
                    OperationSequence = nextSeq
                };
                break;
            }

            default:
                throw new InvalidDataException($"Unsupported attendance event operation '{request.Operation}'");
        }

        if (rewards.Count > 0)
        {
            var grants = new List<LocalAssetGrant>(rewards.Count);
            foreach (var r in rewards)
            {
                var template = catalog.GetRewardTemplate(r.Grant.TemplateId)
                    ?? fallbackTemplates?.Get(r.Grant.TemplateId)
                    ?? throw new InvalidDataException($"Event reward item template {r.Grant.TemplateId} is unavailable");
                grants.Add(LocalGiftBoxRules.Grant(template, r.Grant.Count, now));
            }

            // 优先进普通背包，背包满或明确要求邮件直发(如 2370 自动每日签到)时投递角色系统邮箱
            bool forceMail = rewards.Any(r => r.ForceMail);
            bool deliveredToBag = false;
            if (!forceMail)
            {
                try
                {
                    nextAssets = LocalAssetMutations.PlanGrant(account, nextAssets, grants.ToArray());
                    (nextAssets, _) = LocalContractActivation.ActivateNewInventoryContracts(before, nextAssets, now);
                    assetsChanged = true;
                    deliveredToBag = true;
                }
                catch (InvalidDataException)
                {
                }
            }
            if (!deliveredToBag)
            {
                var workingCharacter = nextCharacter;
                LocalRewardReceipt? lastReceipt = null;
                for (int i = 0; i < rewards.Count; i++)
                {
                    var r = rewards[i];
                    var draft = new LocalSystemMailDraft(MailSender, r.MailTitle, r.MailBody, 0, [grants[i]]);
                    var delivery = LocalMailboxRules.Deliver(
                        workingCharacter.Id,
                        workingCharacter.Gameplay.Mailbox,
                        r.KeySuffix,
                        draft,
                        checked((uint)nowSec));
                    workingCharacter = workingCharacter with
                    {
                        Gameplay = workingCharacter.Gameplay with { Mailbox = delivery.Next }
                    };
                    if (delivery.Created)
                        mailDelivered = true;
                    lastReceipt = new LocalRewardReceipt(
                        r.KeySuffix,
                        $"op={request.Operation},arg0={request.Arg0},arg1={request.Arg1}",
                        $"mail={delivery.MailId},item={r.Grant.TemplateId},count={r.Grant.Count}")
                    {
                        NoAssetGrants = true
                    };
                }
                nextCharacter = workingCharacter;
                nextAssets = LocalAssetMutations.PlanChange(account, nextAssets, [], [], new(), lastReceipt, nextCharacter);
                assetsChanged = true;
            }
        }

        return new Client110AttendanceEventsPlan(
            request,
            previous,
            nextState,
            nextCharacter,
            nextAssets,
            nowSec,
            assetsChanged,
            mailDelivered,
            battlePassChanged,
            accountCargoUpgraded,
            phaseCheckinNotice);
    }

    public static bool SameState(Client110AttendanceEventsState a, Client110AttendanceEventsState b)
    {
        var left = a.Normalize();
        var right = b.Normalize();
        var leftFm = left.CharacterFatigueMileage ?? ImmutableDictionary<string, uint>.Empty;
        var rightFm = right.CharacterFatigueMileage ?? ImmutableDictionary<string, uint>.Empty;
        bool sameFm = leftFm.Count == rightFm.Count
            && leftFm.All(kv => rightFm.TryGetValue(kv.Key, out uint rv) && rv == kv.Value);
        var leftPc = left.PhaseCheckin ?? ImmutableDictionary<string, Client110PhaseCheckinProgress>.Empty;
        var rightPc = right.PhaseCheckin ?? ImmutableDictionary<string, Client110PhaseCheckinProgress>.Empty;
        bool samePc = leftPc.Count == rightPc.Count
            && leftPc.All(kv => rightPc.TryGetValue(kv.Key, out var rv) && rv == kv.Value);
        return left.OperationSequence == right.OperationSequence
            && sameFm
            && samePc
            && left.Daily2370 == right.Daily2370
            && left.HoneyTime313 == right.HoneyTime313
            && left.BattlePassCommunity == right.BattlePassCommunity
            && left.EventCenter.LastTabType == right.EventCenter.LastTabType
            && left.EventCenter.DismissedRedDots.SequenceEqual(right.EventCenter.DismissedRedDots)
            && left.Weekly2208.SeasonStartWeekPeriod == right.Weekly2208.SeasonStartWeekPeriod
            && left.Weekly2208.CurrentWeekPeriod == right.Weekly2208.CurrentWeekPeriod
            && left.Weekly2208.DungeonClearCount == right.Weekly2208.DungeonClearCount
            && left.Weekly2208.AttendedThisWeek == right.Weekly2208.AttendedThisWeek
            && left.Weekly2208.TotalAttendedWeeks == right.Weekly2208.TotalAttendedWeeks
            && left.Weekly2208.BonusUsedCount == right.Weekly2208.BonusUsedCount
            && left.Weekly2208.WeeklyClaimedMask == right.Weekly2208.WeeklyClaimedMask
            && left.Weekly2208.TotalClaimedMask == right.Weekly2208.TotalClaimedMask
            && left.Weekly2208.SpecialRewardClaimed == right.Weekly2208.SpecialRewardClaimed
            && left.Weekly2208.AttendedWeekIndices.SequenceEqual(right.Weekly2208.AttendedWeekIndices);
    }

    private static int ComputeFullHoneyDailySeconds(Client110HoneyTimeConfig? config)
    {
        if (config is null || config.DailyTiers.IsDefaultOrEmpty)
            return 3600;
        int total = 0;
        for (int i = 0; i < config.DailyTiers.Length; i++)
            total += config.DailyTiers[i].DurationSeconds;
        return total;
    }

    private static int CumulativeHoneyDailySeconds(Client110HoneyTimeConfig config, int tierIndex)
    {
        int total = 0;
        for (int i = 0; i <= tierIndex && i < config.DailyTiers.Length; i++)
            total += config.DailyTiers[i].DurationSeconds;
        return total;
    }

    private static byte FindNextUnmarkedWeek(uint claimedMask, int duration, int currentWeek)
    {
        for (int w = 1; w <= duration; w++)
        {
            if ((claimedMask & (1u << w)) == 0)
                return (byte)w;
        }
        return (byte)Math.Clamp(currentWeek, 1, duration);
    }
}

public sealed class Client110AttendanceEventsExecutor(
    ILocalAssetsStore assetsStore,
    IClient110AttendanceEventsStore eventsStore,
    Client110AttendanceEventCatalogData catalog,
    Func<LocalBattlePassDefinition?>? battlePass,
    ILocalItemTemplates? fallbackTemplates,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null,
    Func<LocalAccountCargoDefinition?>? accountCargo = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110AttendanceEventsCommand req)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        var now = (clock ?? (() => DateTimeOffset.UtcNow))();
        var passDef = battlePass?.Invoke();

        CommandEffect Reject(string reason, Client110AttendanceEventsState? current = null) => new(
            "Client110AttendanceEvents",
            new Client110AttendanceEventsOutcome(
                false,
                Client110AttendanceEventsRules.NormalizeForTime(current, catalog, passDef, now),
                Reason: reason,
                Account: account,
                Before: before,
                Assets: before));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject("LeaseLost");

        if (account.Selected is null)
            return Reject("Selected character is absent");

        Client110AttendanceEventsState? currentState = null;
        try
        {
            var candidate = before?.BelongsTo(account) == true ? before : null;
            before = await assetsStore.ReadAssetsAsync(account, candidate, token);
            LocalAssetsRules.Validate(before, account);
            currentState = await eventsStore.ReadClient110AttendanceEventsAsync(account, token);

            var cursor = context.Snapshot.Get<Client110AttendanceClock>();
            if (req.SettlesOnlineTime)
            {
                if (cursor is null || cursor.Owner != account.OwnerGuid || cursor.Epoch != account.Epoch)
                    cursor = new Client110AttendanceClock(account.OwnerGuid, account.Epoch, now);
                int elapsed = cursor.Elapsed(account, now);
                req = req with { AddOnlineSeconds = elapsed };
                if (elapsed > 0)
                    cursor = cursor with { Through = cursor.Through.AddSeconds(Math.Floor((now - cursor.Through).TotalSeconds)) };
            }

            var plan = Client110AttendanceEventsRules.Plan(
                account,
                before,
                currentState,
                req,
                catalog,
                passDef,
                fallbackTemplates,
                now,
                accountCargo?.Invoke());

            if (Client110AttendanceEventsRules.SameState(plan.Previous, plan.Next)
                && !plan.AssetsChanged && !plan.MailDelivered && !plan.BattlePassChanged && !plan.AccountCargoUpgraded)
            {
                return new CommandEffect(
                    "Client110AttendanceEvents",
                    new Client110AttendanceEventsOutcome(
                        true,
                        plan.Next,
                        Account: account,
                        Before: before,
                        Assets: before,
                        CharacterFatigueMileage: plan.Next.GetCharacterFatigueMileage(account.Selected.Id)) { Cursor = cursor });
            }

            var write = await eventsStore.PrepareClient110AttendanceEventsAsync(account, before, plan, token);
            try
            {
                var outcome = new Client110AttendanceEventsOutcome(
                    true,
                    plan.Next,
                    Account: write.ProposedAccount,
                    Before: before,
                    Assets: write.ProposedAssets,
                    AssetsChanged: plan.AssetsChanged,
                    MailDelivered: plan.MailDelivered,
                    BattlePassChanged: plan.BattlePassChanged,
                    AccountCargoUpgraded: plan.AccountCargoUpgraded,
                    CharacterFatigueMileage: plan.Next.GetCharacterFatigueMileage(account.Selected.Id),
                    PhaseCheckinNotice: plan.PhaseCheckinNotice) { Cursor = cursor };
                return new CommandEffect(
                    "Client110AttendanceEvents",
                    Prepared: new LocalDungeonPreparedEffect(
                        write,
                        new CommandEffect("Client110AttendanceEvents", outcome),
                        Reject("PersistenceFailure", currentState)));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Reject("LeaseLost", currentState); }
        catch (LocalEntryPersistenceException ex) { return Reject(ex.Phase, currentState); }
        catch (InvalidDataException ex) { return Reject(ex.Message, currentState); }
    }
}
