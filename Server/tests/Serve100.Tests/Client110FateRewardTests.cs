using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class Client110FateRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Fate materials retain the frozen legacy plan across upgrades and reloads",Legacy);
        yield return ("110CN Fate material mail grants once per tier including a higher clear on the same day",Milestones);
        yield return ("110CN Fate materials reset at 06:00 and partial runs never earn challenge bonuses",Calendar);
        yield return ("110CN Fate material mail fails closed on overflow and invalid definitions",Failure);
    }
    private static readonly DateTimeOffset At=new(2026,12,22,5,59,59,TimeSpan.FromHours(8));
    private static LocalFateDefinition Definition()
    {
        var d=FateRulesTests.Definition();
        LocalFatePhaseReward Grant(uint id,uint count)=>new(d.Rewards[0].Template with {TemplateId=id},count);
        return d with {Client110Rewards=new([Grant(10327281,12),Grant(10327282,12),Grant(10334795,10),
            Grant(10344910,10),Grant(10345004,36)],Grant(10345004,18),Grant(10336286,1))};
    }
    private static LocalFateProfile Original(LocalFateDefinition d,byte tier,int count=5)=>
        LocalFateProfile.Empty with {Run=new(Guid.NewGuid(),d.ResourceHash,LocalFateRules.ChoosePresets(d,_=>0))
        {
            Client110Tier=tier,EventId=d.EventId,DungeonId=d.DungeonId,PhaseRewards=d.Rewards,
            Collection=d.Collection,Phase=Math.Max(0,count-1),CompletedPhases=Enumerable.Range(0,count).ToImmutableHashSet()
        }};
    private static LocalMailboxState Deliver(LocalFateDefinition d,LocalFateProfile p,LocalMailboxState mailbox,DateTimeOffset at)
        =>Client110FateRewards.Deliver(10,mailbox,p,d,at);
    private static Task Legacy()
    {
        var d=Definition();
        var legacy=Original(d,0);
        string saved=JsonSerializer.Serialize(legacy);
        Check.False(saved.Contains("Client110Tier"));
        var loaded=JsonSerializer.Deserialize<LocalFateProfile>(saved)!;
        Check.Equal(legacy,loaded);
        LocalFateRules.ValidateProfile(loaded,d);
        var old=Deliver(d,loaded,LocalMailboxState.Empty,At);
        Check.Equal(5,old.Mails.Length);
        Check.True(old.Mails.All(mail=>mail.Attachments.Length==1));
        var changed=loaded.Run! with {Client110Tier=3};
        Check.False(changed==loaded.Run);
        Check.Equal(changed,JsonSerializer.Deserialize<LocalFateRun>(JsonSerializer.Serialize(changed)));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.ValidateProfile(loaded with {Run=changed},d));
        return Task.CompletedTask;
    }
    private static Task Milestones()
    {
        var d=Definition();
        var direct=Deliver(d,Original(d,3),LocalMailboxState.Empty,At);
        Check.Equal(7,direct.Mails.Length);
        Check.Equal(12,direct.Mails.Sum(m=>m.Attachments.Length));
        var normal=Deliver(d,Original(d,1),LocalMailboxState.Empty,At);
        var claims=Enumerable.Range(0,5).Select(i=>LocalFateRules.DayKey(At)+":"+i).ToImmutableHashSet();
        var challenge=Deliver(d,Original(d,2) with {DailyClaims=claims},normal,At);
        Check.Equal(6,challenge.Mails.Length);
        var full=Original(d,3) with {DailyClaims=claims};
        var extreme=Deliver(d,full,challenge,At);
        Check.True(direct.DeliveryReceipts.OrderBy(x=>x.Key).SequenceEqual(extreme.DeliveryReceipts.OrderBy(x=>x.Key)));
        Check.True(ReferenceEquals(extreme,Deliver(d,full,extreme,At)));
        var deleted=extreme with {Mails=extreme.Mails.Select(m=>m with {Deleted=true}).ToImmutableArray()};
        Check.True(ReferenceEquals(deleted,Deliver(d,full,deleted,At)));
        return Task.CompletedTask;
    }
    private static Task Calendar()
    {
        var d=Definition();
        var first=Original(d,3,4);
        var partial=Deliver(d,first,LocalMailboxState.Empty,At);
        Check.Equal(4,partial.Mails.Length);
        Check.True(partial.Mails.All(m=>m.Attachments.Length==2));
        var full=Original(d,3) with {DailyClaims=Enumerable.Range(0,4).Select(i=>LocalFateRules.DayKey(At)+":"+i).ToImmutableHashSet()};
        var prior=Deliver(d,full,partial,At);
        Check.Equal(7,prior.Mails.Length);
        Check.Equal(14,Deliver(d,full,prior,At.AddSeconds(1)).Mails.Length);
        Check.True(ReferenceEquals(prior,Deliver(d,full with {Run=full.Run! with {Settled=true}},prior,At.AddSeconds(1))));
        return Task.CompletedTask;
    }
    private static Task Failure()
    {
        var d=Definition();
        var plan=d.Client110Rewards!;
        LocalFateRules.ValidateDefinition(d);
        void Reject(Client110FateRewards bad)=>Check.Throws<InvalidDataException>(()=>
            LocalFateRules.ValidateDefinition(d with {Client110Rewards=bad}));
        Reject(plan with {Stages=plan.Stages.RemoveAt(0)});
        Reject(plan with {Extreme=plan.Extreme with {Count=0}});
        Reject(plan with {Challenge=plan.Challenge with {Count=uint.MaxValue}});
        Reject(plan with {Challenge=plan.Challenge with {Template=plan.Challenge.Template with {DailyDeletion=true}}});
        var mailbox=LocalMailboxState.Empty;
        for(int i=0;i<94;i++)mailbox=LocalMailboxRules.Deliver(10,mailbox,"fixture-"+i,
            new("系统","通知","通知",1,[]),(uint)At.ToUnixTimeSeconds()).Next;
        Check.Throws<InvalidDataException>(()=>Deliver(d,Original(d,3),mailbox,At));
        Check.Equal(94,mailbox.DeliveryReceipts.Count);
        Check.True(mailbox.Mails.All(m=>m.Attachments.IsEmpty));
        return Task.CompletedTask;
    }
}
