using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110DumplingMissionTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dumpling4163 original27 missions count committed serving and reset daily weekly cumulative scopes",Counters);
        yield return("Dumpling4163 claim refuses unmet goals and repeats without reward or daily-completion inflation",Claims);
        yield return("Dumpling4163 full bag falls back to one stable reward mail",FullBag);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Dumpling4163 actual PVF27 missions retain original rewards and host fixed-expiration policy",ActualPvf);
    }
    private static Task ActualPvf()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var templates=new LocalPvfItemTemplates(resources);
        var festival = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        Check.True(Client110DumplingMissionSupport.Load(resources, templates, Client110FestivalCatalog.Empty).Catalog is null);
        var catalog = Client110DumplingMissionSupport.Load(resources, templates, festival).Catalog
            ?? throw new InvalidDataException("Event 4163 must load its mission catalog when enabled");
        Check.Equal(27,catalog.Missions.Length);Check.True(catalog.Missions.SequenceEqual(Client110DumplingHouseMissions.Original));
        var routes = new LocalTownRoutes(resources) { RelaxedClient110QuestGates = true };
        routes.Prepare();
        var actor = TownRouteCatalogTests.Character(110) with { Town = 38, Area = 1, X = 561, Y = 234 };
        var target = new LocalTownPoint(127, 0, 467, 257, 5);
        Check.True(routes.AllowsNpcWarp(actor, LocalTownRules.Point(actor), target, 500000036));
        var inside = actor with { Town = 127, Area = 0, X = 467, Y = 257 };
        var back = new LocalTownPoint(38, 1, 544, 311, 5);
        Check.Equal(back, routes.ResolveTransition(inside, target, back));
        bool fixedPolicy=LocalFixedExpirationPolicy.DisableFixedExpirations,allPolicy=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            var now=DateTimeOffset.Parse("2026-12-08T12:00:00+08:00");
            LocalFixedExpirationPolicy.DisableFixedExpirations=false;LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
            var oldReward=catalog.Templates[490034017];
            Check.True(oldReward.ResourceExpiration is {} expiry&&expiry<now.ToUnixTimeSeconds(),"Original event reward has its historical fixed expiry");
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(oldReward,1,now));
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            foreach(var row in catalog.Missions)
            {
                var template=catalog.Templates[row.TemplateId];Check.Equal(LocalItemKind.Stackable,template.Kind);
                var grant=LocalGiftBoxRules.Grant(template,row.Count,now);
                Check.Equal(row.TemplateId,grant.Template.TemplateId);Check.Equal(row.Count,grant.Count);
                Check.True(grant.Attributes.ExpiresAt is null,"Existing110 fixed-expiration policy suppresses only the old deadline");
            }
        }
        finally{LocalFixedExpirationPolicy.DisableFixedExpirations=fixedPolicy;LocalFixedExpirationPolicy.DisableAllItemExpirations=allPolicy;}
        return Task.CompletedTask;
    }
    internal static Client110DumplingMissionCatalog SampleCatalog()
        =>new(new('A',64),Client110DumplingHouseMissions.Original,Client110DumplingHouseMissions.Original.Select(m=>m.TemplateId).Distinct()
            .ToImmutableDictionary(id=>id,id=>new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64))));
    private static Task Counters()
    {
        long now=DateTimeOffset.Parse("2026-12-08T12:00:00+08:00").ToUnixTimeSeconds();
        var state=new Client110DumplingHouseState();
        for(int i=0;i<34;i++)state=Client110DumplingHouseMissions.RecordServing(state,15,true,now);
        Check.Equal(510,state.DailyScore);Check.Equal(510,state.TotalScore);Check.Equal(34,state.ServingCount);Check.Equal(34,state.VerySatisfiedCount);
        Check.Equal(500,Client110DumplingHouseMissions.Progress(state,Client110DumplingHouseMissions.Original[0]));
        state=Client110DumplingHouseMissions.RecordServing(state,0,false,now);
        Check.Equal(510,state.DailyScore);Check.Equal(510,state.TotalScore);
        Check.Equal(35,state.ServingCount);Check.Equal(34,state.VerySatisfiedCount);
        Check.Equal(35,state.MissionDailyServing);Check.Equal(35,state.MissionWeeklyServing);
        state=Client110DumplingHouseMissions.RecordMakeDumpling(state,now);
        state=Client110DumplingHouseMissions.RecordClean(state,now);
        Check.Equal(1,state.MissionDailyClean);Check.Equal(1,state.MissionWeeklyClean);Check.Equal(1,state.MissionTotalClean);
        var body=new byte[389];Client110DumplingHouseMissions.ProjectNativeInfo(body,state,now);
        for(int i=0;i<27;i++)Check.Equal(i,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(0x82+9*i)));
        Check.Equal(500,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(0x86)));
        var tomorrow=Client110DumplingHouseMissions.Normalize(state,now+86400);
        Check.Equal(0,tomorrow.DailyScore);Check.Equal(510,tomorrow.TotalScore);Check.Equal(0,tomorrow.MissionDailyServing);Check.Equal(35,tomorrow.MissionWeeklyServing);
        var nextWeek=Client110DumplingHouseMissions.Normalize(state,now+7*86400);
        Check.Equal(0,nextWeek.MissionWeeklyServing);Check.Equal(35,nextWeek.ServingCount);Check.Equal(1,nextWeek.MissionTotalClean);
        return Task.CompletedTask;
    }
    private static Task Claims()
    {
        var (account,assets,_)=LocalDamageFontTests.Seed();var now=DateTimeOffset.Parse("2026-12-08T12:00:00+08:00");
        var state=Client110DumplingHouseMissions.Normalize(new(),now.ToUnixTimeSeconds());var catalog=SampleCatalog();
        Check.Throws<InvalidDataException>(()=>Client110DumplingHouseMissions.Plan(account,assets,state,0,catalog,now));
        Check.Throws<InvalidDataException>(()=>Client110DumplingHouseMissions.Plan(account,assets,state,27,catalog,now));
        for(int i=0;i<34;i++)state=Client110DumplingHouseMissions.RecordServing(state,15,true,now.ToUnixTimeSeconds());
        var plan=Client110DumplingHouseMissions.Plan(account,assets,state,0,catalog,now);
        Check.True(plan.AssetsChanged&&!plan.MailDelivered&&!plan.Replay);Check.True(plan.Next.MissionClaimed.Contains(0));
        Check.Equal(1,plan.Next.MissionTotalDailyScoreCompletions);Check.Equal(1,plan.Next.MissionWeeklyDailyScoreCompletions);
        var replay=Client110DumplingHouseMissions.Plan(account,assets,plan.Next,0,catalog,now);
        Check.True(replay.Replay&&!replay.AssetsChanged&&!replay.MailDelivered);Check.Equal(1,replay.Next.MissionTotalDailyScoreCompletions);
        Check.True(ReferenceEquals(assets,replay.Assets));
        var tomorrow=Client110DumplingHouseMissions.Normalize(plan.Next,now.AddDays(1).ToUnixTimeSeconds());
        Check.True(!tomorrow.MissionClaimed.Contains(0));Check.Equal(1,tomorrow.MissionTotalDailyScoreCompletions);
        Check.Throws<InvalidDataException>(()=>Client110DumplingHouseMissions.Plan(account,assets,tomorrow,0,catalog,now.AddDays(1)));
        return Task.CompletedTask;
    }
    private static Task FullBag()
    {
        var (account,assets,_)=LocalDamageFontTests.Seed();var now=DateTimeOffset.Parse("2026-12-08T12:00:00+08:00");
        var filler=new LocalItemTemplate(9900001,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('C',64));
        for(int i=0;i<200;i++)
        {
            try
            {
                assets=LocalAssetMutations.PlanGrant(account,assets,[LocalGiftBoxRules.Grant(filler,1,now)]);
                assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item));
            }
            catch(InvalidDataException){break;}
        }
        var state=Client110DumplingHouseMissions.Normalize(new(),now.ToUnixTimeSeconds()) with {DailyScore=500};
        var plan=Client110DumplingHouseMissions.Plan(account,assets,state,0,SampleCatalog(),now);
        Check.True(plan.MailDelivered&&!plan.AssetsChanged);Check.Equal(1,plan.Character.Gameplay.Mailbox.Mails.Length-account.Selected!.Gameplay.Mailbox.Mails.Length);
        var mail=plan.Character.Gameplay.Mailbox.Mails.Last();Check.Equal(490034017U,mail.Attachments.Single().Asset.Template.TemplateId);
        var replay=Client110DumplingHouseMissions.Plan(account,assets,plan.Next,0,SampleCatalog(),now);
        Check.True(replay.Replay&&!replay.MailDelivered);
        return Task.CompletedTask;
    }
}
