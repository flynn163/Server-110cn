using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradConquestStage(int Dungeon,int DurationSeconds,int Scene,int Floor,int RewardItem,int RewardCount,
    int BonusItem,int BonusCount,int RankItem,int Power,int OverPower,ImmutableArray<int> RankThresholds,int Group)
{
    public bool Final=>Scene==2;
}
public sealed record LocalAradConquestZone(int Id,ImmutableArray<LocalAradConquestStage> Stages,int MaxParallel,int HiddenRate,int HiddenItem);
public sealed record LocalAradConquestCatalog(ImmutableSortedDictionary<int,LocalAradConquestZone> Zones,
    ImmutableSortedDictionary<int,int> Limits,ImmutableArray<int> RestSeconds,ImmutableArray<byte> Attributes,
    ImmutableDictionary<(byte Job,byte Grow),ImmutableArray<byte>> CharacterAttributes,
    int AttributeScore,int PowerScore,int MaxOnlineScore,int ScorePerMinute);

public sealed record LocalAradConquestRest(int Count,DateTimeOffset Until);
public sealed record LocalAradConquestRun(Guid Id,int Dungeon,int Status,DateTimeOffset Started,DateTimeOffset ReadyAt,
    DateTimeOffset OnlineThrough,double OnlineSeconds,ImmutableArray<LocalAradMember> Members,ImmutableArray<byte> Attributes,
    int BaseScore,int Score,bool Hidden,bool Claimed,ImmutableSortedDictionary<int,int> Rewards);
public sealed record LocalAradConquestState(DateOnly Week)
{
    public DateOnly AttributeDay {get;init;}
    public int Zone {get;init;}
    public ImmutableDictionary<int,ImmutableArray<byte>> Attributes {get;init;}=ImmutableDictionary<int,ImmutableArray<byte>>.Empty;
    public ImmutableDictionary<int,LocalAradConquestRun> Runs {get;init;}=ImmutableDictionary<int,LocalAradConquestRun>.Empty;
    public ImmutableDictionary<int,int> Clears {get;init;}=ImmutableDictionary<int,int>.Empty;
    public ImmutableDictionary<int,int> Claims {get;init;}=ImmutableDictionary<int,int>.Empty;
    public ImmutableDictionary<string,LocalAradConquestRest> Rest {get;init;}=ImmutableDictionary<string,LocalAradConquestRest>.Empty;
}
public sealed partial record LocalAradAccountState
{
    public LocalAradConquestState? Conquest {get;init;}
}
public sealed class LocalAradConquestRejection(ushort code,string reason):Exception(reason)
{
    public ushort Code {get;}=code;
}
public static class LocalAradConquestRules
{
    private static string Key(LocalAradMember member)=>$"{member.Server}/{member.Character}/{member.Mercenary}";
    public static bool Busy(LocalAradAccountState state,LocalAradMember member)=>member!=default&&
        state.Conquest?.Runs.Values.Any(r=>r.Status==1&&r.Members.Contains(member))==true;
    public static uint ReadyAt(LocalAradAccountState state,LocalAradMember member)=>
        state.Conquest?.Rest.GetValueOrDefault(Key(member)) is {} rest?checked((uint)rest.Until.ToUnixTimeSeconds()):0;

    public static LocalAradAccountState Refresh(LocalAradAccountState account,LocalAradConquestCatalog catalog,
        DateTimeOffset now,int entropySeed,DateTimeOffset? onlineFrom=null)
    {
        var day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date);
        var week=day.AddDays(-(((int)day.DayOfWeek+3)%7));
        var state=account.Conquest;
        if(state?.Week>week||state?.AttributeDay>day)throw new InvalidDataException("Conquest clock moved behind saved period");
        if(state?.Week!=week)state=new(week);
        if(state.AttributeDay!=day)
        {
            var rng=new Random(entropySeed);
            var attributes=ImmutableDictionary.CreateBuilder<int,ImmutableArray<byte>>();
            foreach(var stage in catalog.Zones.Values.SelectMany(z=>z.Stages))
            {
                byte[] pool=catalog.Attributes.ToArray();
                int count=stage.Final?5:3;
                for(int i=0;i<count;i++)
                {
                    int selected=rng.Next(i,pool.Length);
                    (pool[i],pool[selected])=(pool[selected],pool[i]);
                }
                attributes.Add(stage.Dungeon,[..pool.Take(count)]);
            }
            state=state with {AttributeDay=day,Attributes=attributes.ToImmutable()};
        }
        foreach(var original in state.Runs.Values.Where(r=>r.Status==1))
        {
            var run=original;
            if(onlineFrom is {} from&&now>run.OnlineThrough&&now>from)
            {
                var start=from>run.OnlineThrough?from:run.OnlineThrough;
                if(start<run.Started)start=run.Started;
                double bonus=Math.Max(0,Math.Min((now-start).TotalSeconds,(run.ReadyAt-start).TotalSeconds/2));
                run=run with {ReadyAt=run.ReadyAt.AddSeconds(-bonus),OnlineThrough=now,OnlineSeconds=run.OnlineSeconds+bonus};
            }
            if(now>=run.ReadyAt)
            {
                var zone=catalog.Zones[state.Zone];
                var stage=zone.Stages.Single(s=>s.Dungeon==run.Dungeon);
                int score=checked(run.BaseScore+(int)Math.Min(catalog.MaxOnlineScore,run.OnlineSeconds/60*catalog.ScorePerMinute));
                int rank=Math.Max(0,stage.RankThresholds.Count(threshold=>score>=threshold)-1);
                var rewards=ImmutableSortedDictionary.CreateBuilder<int,int>();
                rewards[stage.RewardItem]=stage.RewardCount;rewards[stage.BonusItem]=stage.BonusCount;
                if(rank>0)rewards[stage.RankItem]=rank;
                if(run.Hidden&&zone.HiddenItem>0)rewards[zone.HiddenItem]=1;
                run=run with {Status=2,Score=score,Rewards=rewards.ToImmutable()};
                state=Rest(state,run,catalog,run.ReadyAt);
            }
            if(!ReferenceEquals(run,original))state=state with {Runs=state.Runs.SetItem(run.Dungeon,run)};
        }
        return ReferenceEquals(state,account.Conquest)?account:account with {Conquest=state};
    }

    private static LocalAradConquestState Rest(LocalAradConquestState state,LocalAradConquestRun run,LocalAradConquestCatalog catalog,DateTimeOffset at)
    {
        var rest=state.Rest.ToBuilder();
        foreach(var member in run.Members.Where(m=>m!=default))
        {
            string key=Key(member);
            int count=Math.Min(5,(rest.GetValueOrDefault(key)?.Count??0)+1);
            rest[key]=new(count,at.AddSeconds(catalog.RestSeconds[count-1]));
        }
        return state with {Rest=rest.ToImmutable()};
    }

    public static LocalAradAccountState Start(LocalAradAccountState account,LocalAradRoster roster,LocalAradConquestCatalog catalog,
        int zoneId,int dungeon,ImmutableArray<LocalAradMember> members,DateTimeOffset now,Guid runId,int hiddenRoll)
    {
        var state=account.Conquest??throw new InvalidDataException("Conquest calendar is uninitialized");
        if(!catalog.Zones.TryGetValue(zoneId,out var zone))throw new LocalAradConquestRejection(294,"Unknown conquest zone");
        var stage=zone.Stages.SingleOrDefault(s=>s.Dungeon==dungeon)??throw new LocalAradConquestRejection(295,"Unknown conquest dungeon");
        if(state.Zone!=0&&state.Zone!=zoneId)throw new LocalAradConquestRejection(19,"Another weekly zone is selected");
        if(state.Runs.GetValueOrDefault(dungeon) is {Status:not 0})throw new LocalAradConquestRejection(18,"Dungeon already dispatched");
        if(zone.Stages.Any(s=>s.Floor<stage.Floor&&state.Clears.GetValueOrDefault(s.Dungeon)==0&&state.Runs.GetValueOrDefault(s.Dungeon)?.Status!=2))
            throw new LocalAradConquestRejection(272,"Previous floors are incomplete");
        var active=state.Runs.Values.Where(r=>r.Status!=0).ToArray();
        if(active.Length>=zone.MaxParallel||stage.Final&&active.Length!=0||active.Any(r=>zone.Stages.Single(s=>s.Dungeon==r.Dungeon).Final))
            throw new LocalAradConquestRejection(273,"Conquest dispatch capacity reached");
        roster.ValidateMembers(members);
        var team=members.Where(m=>m!=default).ToArray();
        if(members.Length!=8||team.Length!=(stage.Final?8:4)||!stage.Final&&members.Skip(4).Any(m=>m!=default))
            throw new LocalAradConquestRejection(297,"Conquest team has the wrong size");
        if(!account.TutorialCompleted)throw new LocalAradConquestRejection(275,"Complete the Arad adventure tutorial first");
        if(team.Any(m=>Busy(account,m)||account.Battle?.Members.Contains(m)==true))throw new LocalAradConquestRejection(276,"A team member is busy");
        if(team.Any(m=>state.Rest.GetValueOrDefault(Key(m))?.Until>now))throw new LocalAradConquestRejection(296,"A team member is resting");
        int reserved=active.Count(r=>zone.Stages.Single(s=>s.Dungeon==r.Dungeon).Group==stage.Group);
        if(state.Claims.GetValueOrDefault(stage.Group)+reserved>=catalog.Limits[stage.Group])
            throw new LocalAradConquestRejection(246,"Weekly group limit reached");
        long power=0;int matches=0;
        var attributes=state.Attributes[dungeon];
        foreach(var member in team)
        {
            var unit=roster.Require(member);power+=unit.Power;
            matches+=catalog.CharacterAttributes[(unit.Job,unit.Grow)].Intersect(attributes).Count();
        }
        if(power<stage.Power)throw new LocalAradConquestRejection(0,"Conquest team power is too low");
        if(runId==Guid.Empty||hiddenRoll is <0 or >=1000)throw new InvalidDataException("Invalid conquest dispatch entropy");
        int score=checked(matches*catalog.AttributeScore+(int)(Math.Clamp((double)(power-stage.Power)/Math.Max(1,stage.OverPower-stage.Power),0,1)*catalog.PowerScore));
        var run=new LocalAradConquestRun(runId,dungeon,1,now,now.AddSeconds(stage.DurationSeconds),now,0,members,attributes,score,score,
            hiddenRoll<zone.HiddenRate,false,ImmutableSortedDictionary<int,int>.Empty);
        return account with {Conquest=state with {Zone=zoneId,Runs=state.Runs.SetItem(dungeon,run)}};
    }

    public static LocalAradAccountState Finish(LocalAradAccountState account,LocalAradConquestCatalog catalog,int zone,int dungeon,
        bool claim,DateTimeOffset now,out LocalAradConquestRun? payout)
    {
        payout=null;
        var state=account.Conquest;
        if(state is null||state.Zone!=zone||!state.Runs.TryGetValue(dungeon,out var run))
            throw new LocalAradConquestRejection(3,"Conquest dispatch does not exist");
        if(claim)
        {
            if(run.Claimed)return account;
            if(run.Status!=2)throw new LocalAradConquestRejection(19,"Conquest dispatch is not ready to claim");
            int group=catalog.Zones[zone].Stages.Single(s=>s.Dungeon==dungeon).Group;
            state=state with {Claims=state.Claims.SetItem(group,checked(state.Claims.GetValueOrDefault(group)+1)),
                Clears=state.Clears.SetItem(dungeon,checked(state.Clears.GetValueOrDefault(dungeon)+1))};
            payout=run;run=run with {Status=0,Claimed=true};
        }
        else
        {
            if(run.Status==0&&!run.Claimed)return account;
            if(run.Status!=1)throw new LocalAradConquestRejection(19,"Only a running dispatch can be cancelled");
            state=Rest(state,run,catalog,now);run=run with {Status=0};
        }
        return account with {Conquest=state with {Runs=state.Runs.SetItem(dungeon,run)}};
    }
}
