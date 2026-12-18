namespace Serve100.Game;

public enum LocalCashPurchasePeriod { Lifetime=0,Daily=1,Weekly=101,Monthly=102 }
public sealed record LocalCashPurchasePolicy(uint Limit,LocalCashPurchasePeriod Period);
public sealed record LocalCashPurchaseWindow(long Start,long Reset,uint Used,bool Future)
{
    // A transition can make the effective window shorter than the persisted calendar bucket.
    internal long CommitStart {get;init;}=Start;
}

public sealed partial record LocalGameplayProfile
{
    public System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchaseCount> CharacterCashPurchases { get; init; }
        =System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
}

public static class LocalCashPurchaseLimits
{
    public static LocalCashPurchaseWindow Resolve(LocalCashPurchasePeriod period,DateTimeOffset now,LocalCashPurchaseCount? previous,
        DayOfWeek? weeklyReset=null)
    {
        long start=PeriodStart(period,now,weeklyReset);
        long commitStart=start;
        long reset=period==LocalCashPurchasePeriod.Weekly?checked(start+7*86400):NextPeriodStart(period,now);
        long unix=now.ToUnixTimeSeconds();
        if(period==LocalCashPurchasePeriod.Weekly && weeklyReset is null && previous is {PeriodStart:>0} && previous.PeriodStart<=unix)
        {
            var legacy=DateTimeOffset.FromUnixTimeSeconds(previous.PeriodStart).ToOffset(TimeSpan.FromHours(8));
            // Before the matched Monday anchor was recovered, this server wrote Thursday06 buckets.
            // Finish an existing live bucket once; new purchases without it always use Monday.
            if(legacy.DayOfWeek==DayOfWeek.Thursday && legacy.TimeOfDay==TimeSpan.FromHours(6))
            {
                long transition=checked(previous.PeriodStart+7*86400);
                if(unix<transition)
                {commitStart=start=previous.PeriodStart;reset=transition;}
                else
                    // Store Monday as usual, but a rollback past Thursday would restore the old quota.
                    commitStart=Math.Max(start,transition);
            }
        }
        return new(start,reset,previous?.PeriodStart==start?previous.Count:0,previous is not null&&previous.PeriodStart>start)
            {CommitStart=commitStart};
    }
    public static long PeriodStart(LocalCashPurchasePeriod period,DateTimeOffset now,DayOfWeek? weeklyReset=null)=>period switch
    {
        LocalCashPurchasePeriod.Lifetime=>1,LocalCashPurchasePeriod.Daily=>DayStart(now),
        LocalCashPurchasePeriod.Weekly=>WeekStart(now,weeklyReset??DayOfWeek.Monday),LocalCashPurchasePeriod.Monthly=>MonthStart(now),
        _=>throw new InvalidDataException("Unsupported account cash purchase period")
    };
    public static long NextPeriodStart(LocalCashPurchasePeriod period,DateTimeOffset now)=>period switch
    {
        LocalCashPurchasePeriod.Lifetime=>0x7FFF53F0,LocalCashPurchasePeriod.Daily=>checked(DayStart(now)+86400),
        LocalCashPurchasePeriod.Weekly=>checked(WeekStart(now)+7*86400),LocalCashPurchasePeriod.Monthly=>NextMonthStart(now),
        _=>throw new InvalidDataException("Unsupported account cash purchase period")
    };
    // Native period102 message300000150 specifies day1 06:00; this Chinese server uses UTC+8.
    public static long MonthStart(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,1,6,0,0,local.Offset);
        return (local<reset?reset.AddMonths(-1):reset).ToUnixTimeSeconds();
    }
    public static long NextMonthStart(DateTimeOffset now)
        =>DateTimeOffset.FromUnixTimeSeconds(MonthStart(now)).ToOffset(TimeSpan.FromHours(8)).AddMonths(1).ToUnixTimeSeconds();
    // Existing server calendar policy, shared with fatigue and daily item deletion.
    public static long DayStart(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        return (local<reset?reset.AddDays(-1):reset).ToUnixTimeSeconds();
    }

    // Native period101 message300000149: Monday06:00, interpreted in the Chinese server timezone.
    public static long WeekStart(DateTimeOffset now,DayOfWeek resetDay=DayOfWeek.Monday)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        reset=reset.AddDays(-((7+(int)local.DayOfWeek-(int)resetDay)%7));
        if(local<reset)reset=reset.AddDays(-7);
        return reset.ToUnixTimeSeconds();
    }
}
