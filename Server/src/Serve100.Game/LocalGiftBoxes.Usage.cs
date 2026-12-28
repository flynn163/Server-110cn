using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalGiftBoxAccumulatedReward(uint Count,ImmutableArray<LocalGiftBoxReward> Rewards);
public sealed record LocalGiftBoxUsagePolicy(bool ConsumeSource=true,uint CooldownMilliseconds=0,uint DailyLimit=0,
    uint WeeklyLimit=0,byte WeeklyResetDay=4)
{
    public uint CooldownGroup { get; init; }
    public uint AccumulatedLimit { get; init; }
    public ImmutableArray<LocalGiftBoxAccumulatedReward> AccumulatedRewards { get; init; }=[];
}
public sealed record LocalGiftBoxUseState(long Day,long Week,uint DailyCount,uint WeeklyCount,uint AccumulatedCount,long NextUseMilliseconds);
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalGiftBoxUseState> GiftBoxUses { get; init; }=ImmutableDictionary<uint,LocalGiftBoxUseState>.Empty;
    public ImmutableDictionary<uint,long> GiftBoxCooldownGroups { get; init; }=ImmutableDictionary<uint,long>.Empty;
}

public static partial class LocalGiftBoxRules
{
    internal static DateTimeOffset UsageDayStart(DateTimeOffset now)
    {
        var local = now.ToOffset(TimeSpan.FromHours(8));
        var day = new DateTimeOffset(local.Year, local.Month, local.Day, 6, 0, 0, local.Offset);
        return local < day ? day.AddDays(-1) : day;
    }

    private static (LocalGameplayProfile Profile,ImmutableArray<LocalGiftBoxReward> Bonus) PlanUsage(
        LocalGameplayProfile profile,LocalGiftBoxDefinition definition,DateTimeOffset now)
    {
        if(definition.Usage is not {} policy)return(profile,[]);
        if(policy.WeeklyResetDay>6 || policy.AccumulatedRewards.IsDefault || policy.AccumulatedRewards.Length>255
            || policy.AccumulatedRewards.Any(r=>r.Count==0 || r.Rewards.IsDefaultOrEmpty)
            || policy.AccumulatedRewards.Select(r=>r.Count).Distinct().Count()!=policy.AccumulatedRewards.Length)
            throw new InvalidDataException("Gift usage policy is invalid");
        bool track=policy.CooldownMilliseconds>0 || policy.DailyLimit>0 || policy.WeeklyLimit>0
            || policy.AccumulatedLimit>0 || !policy.AccumulatedRewards.IsEmpty;
        if(!track)return(profile,[]);
        var day=UsageDayStart(now);
        long dayKey=day.ToUnixTimeSeconds();
        long weekKey=day.AddDays(-((7+(int)day.DayOfWeek-policy.WeeklyResetDay)%7)).ToUnixTimeSeconds();
        uint id=definition.Template.TemplateId;
        var old=profile.GiftBoxUses.GetValueOrDefault(id)??new(0,0,0,0,0,0);
        uint daily=old.Day==dayKey?old.DailyCount:0,weekly=old.Week==weekKey?old.WeeklyCount:0;
        long milliseconds=now.ToUnixTimeMilliseconds();
        if(old.NextUseMilliseconds>milliseconds || policy.CooldownGroup!=0
            && profile.GiftBoxCooldownGroups.GetValueOrDefault(policy.CooldownGroup)>milliseconds)
            throw Reject(LocalGiftFailure.Cooldown,"Gift box cooldown has not elapsed");
        if(policy.DailyLimit>0 && daily>=policy.DailyLimit)throw Reject(LocalGiftFailure.DailyLimit,"Gift daily limit reached");
        if(policy.WeeklyLimit>0 && weekly>=policy.WeeklyLimit)throw Reject(LocalGiftFailure.WeeklyLimit,"Gift weekly limit reached");
        uint maximum=Math.Max(policy.AccumulatedLimit,policy.AccumulatedRewards.Select(r=>r.Count).DefaultIfEmpty().Max());
        uint accumulated=old.AccumulatedCount<maximum?checked(old.AccumulatedCount+1):old.AccumulatedCount;
        var bonus=policy.AccumulatedRewards.Where(r=>r.Count>old.AccumulatedCount && r.Count<=accumulated)
            .SelectMany(r=>r.Rewards).ToImmutableArray();
        long next=checked(milliseconds+policy.CooldownMilliseconds);
        var state=new LocalGiftBoxUseState(dayKey,weekKey,policy.DailyLimit>0?checked(daily+1):0,
            policy.WeeklyLimit>0?checked(weekly+1):0,accumulated,next);
        if(!profile.GiftBoxUses.ContainsKey(id) && profile.GiftBoxUses.Count>=32768)
            throw new InvalidDataException("Gift usage state capacity is full");
        var groups=profile.GiftBoxCooldownGroups;
        if(policy.CooldownGroup!=0 && policy.CooldownMilliseconds>0)
        {
            if(!groups.ContainsKey(policy.CooldownGroup) && groups.Count>=32768)
                throw new InvalidDataException("Gift cooldown state capacity is full");
            groups=groups.SetItem(policy.CooldownGroup,next);
        }
        return(profile with {GiftBoxUses=profile.GiftBoxUses.SetItem(id,state),GiftBoxCooldownGroups=groups},bonus);
    }
}
