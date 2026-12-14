using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestStoryContinuationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Elvenmere area clear quest completes at the area's last floor", ElvenmereAreaClearFloor);
        yield return ("110CN Northmyre independent classes may prove their own connected unchained awakening objective", IndependentAwakeningObjectives);
        yield return ("110CN already-awakened Northmyre story opens its fourteen branches and quest 21095", ActualResources);
    }

    private static Task ActualResources()
    {
        string path=Environment.GetEnvironmentVariable("DNF110_PVF_PATH")??@"C:\Games\110CN\110CN\Script.pvf";
        string profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ??@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(path)||!File.Exists(profile))return Task.CompletedTask;

        (ushort Id,byte Job)[] branches=
            [(3357,11),(3362,1),(3367,0),(3372,7),(3377,2),(3382,5),(3387,3),
             (3392,8),(3398,4),(3403,14),(3408,6),(3413,12),(3418,13),(6875,15)];
        const ushort previous=3355, next=21095, firstAwakening=3368;
        using var provider=new PvfResourceProvider(path,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalQuestCatalog(provider);
        catalog.Prepare(branches.Select(branch=>branch.Id).Concat(new ushort[]{previous,next,firstAwakening}));
        var nextQuest=catalog.Get(next)!;
        Check.True(nextQuest is {UnsupportedReason:null});
        var actor=new LocalCharacter(1,0,"Northmyre",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),
            22,4,657,242,5,0,"SYNTHETIC")
        {
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(previous,1)}}
        };
        var index=provider.ReadIndex("quest",1024*1024);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        foreach(var (id,job) in branches)
        {
            var quest=catalog.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,AwakeningAward:null,AdvancementChain:0}, $"Q{id} must be an ordinary story branch");
            var branch=actor with {Job=job};
            var raw=provider.ReadText(index.Entries[id],1024*1024);
            var unknownRevision=LocalQuestCatalog.Parse(id,raw+"\n",retainUnsupportedEligibility:true,isClient110:true);
            Check.True(LocalQuestsRules.AcceptanceIssue(WithStage(branch,0),quest,catalog) is not null, $"Unawakened Q{id}");
            Check.True(LocalQuestsRules.AcceptanceIssue(WithStage(branch with {Job=16},1),quest,catalog) is not null, $"Wrong job Q{id}");
            Check.True(LocalQuestsRules.AcceptanceIssue(WithStage(branch,2),unknownRevision,catalog) is not null, $"Unknown source Q{id}");

            foreach(byte stage in new byte[]{1,2,3})
            {
                var candidate=WithStage(branch,stage);
                var issue=LocalQuestsRules.AcceptanceIssue(candidate,quest,catalog);
                Check.True(issue is null, $"Q{id} at awakening {stage}: {issue}");
                Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(candidate,catalog).Contains(id), $"Q{id} missing from manual");
                Check.True(LocalQuestsRules.AcceptanceIssue(candidate,nextQuest,catalog) is not null);
                var accepted=LocalQuestsRules.Accept(candidate,assets,quest,catalog);
                Check.True(accepted.Gameplay.Quests.Active.ContainsKey(id));
                var completed=LocalQuestsRules.MarkCompleted(accepted,quest);
                Check.Equal(candidate.Gameplay.Progression.GrowType,completed.Gameplay.Progression.GrowType);
                Check.True(LocalQuestsRules.AcceptanceIssue(completed,nextQuest,catalog) is null, $"Q{id} does not open Q{next}");
            }
        }
        var award=catalog.Get(firstAwakening)!;
        Check.True(award is {UnsupportedReason:null,AwakeningAward.Stage:1});
        Check.True(LocalQuestsRules.AcceptanceIssue(WithStage(actor,0),award,catalog) is null);
        foreach(byte stage in new byte[]{1,2,3})
            Check.True(LocalQuestsRules.AcceptanceIssue(WithStage(actor,stage),award,catalog) is not null);
        return Task.CompletedTask;
    }

    private static Task ElvenmereAreaClearFloor()
    {
        var area1 = Quest(13742, [1]);
        Check.Equal(35, Client110ElvenmereQuestRules.RequiredFloor(area1));
        Check.False(Client110ElvenmereQuestRules.SatisfiedByFloor(area1, 34));
        Check.True(Client110ElvenmereQuestRules.SatisfiedByFloor(area1, 35));
        Check.Equal(60, Client110ElvenmereQuestRules.RequiredFloor(Quest(1, [2])));
        Check.Equal(85, Client110ElvenmereQuestRules.RequiredFloor(Quest(1, [3])));
        Check.Equal(100, Client110ElvenmereQuestRules.RequiredFloor(Quest(1, [4])));
        Check.True(Client110ElvenmereQuestRules.RequiredFloor(Quest(1, [0])) is null);
        Check.True(Client110ElvenmereQuestRules.RequiredFloor(area1 with { Client110Verified = false }) is null);
        Check.True(Client110ElvenmereQuestRules.RequiredFloor(area1 with { Data = [1, 0] }) is null);
        return Task.CompletedTask;
    }

    private static LocalQuestDefinition Quest(ushort id, int[] data)
        => new(id, LocalQuestKind.ClientAction, -1, ImmutableArray.CreateRange(data), "quest", 17, 110,
            -1, -1, -1, "side", 0, [], [], [], [], [], [], [], [],
            null, null)
        { Client110Verified = true, ObjectiveType = Client110ElvenmereQuestRules.ObjectiveType };

    private static Task IndependentAwakeningObjectives()
    {
        foreach ((ushort id, int job) in new (ushort, int)[] { (3423, 9), (3424, 10) })
        {
            var quest = new LocalQuestDefinition(id, LocalQuestKind.ClearMap, -1, [100008696], "quest", 50, 110,
                -1, -1, -1, "epic", 0, [[3355]], [], [], [new(job, 0, -1)], [], [], [], [],
                new(job, 0), null) { DestinationDungeons = [7123], Client110Verified = true };
            var room = new LocalDungeonRoom(0, 0, 100008696, []);
            var maze = new LocalDungeonDefinition(7123, 50, 1, 0, 0, room)
                { Rooms = [room], QuestConnections = ImmutableHashSet.Create(id) };
            var run = LocalDungeonState.Empty with { Definition = maze };
            LocalQuestsRules.RequireDungeonObjective(quest, run);
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.RequireDungeonObjective(quest with { Client110Verified = false }, run));
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.RequireDungeonObjective(quest, run with
                { Definition = maze with { QuestConnections = ImmutableHashSet<ushort>.Empty } }));
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.RequireDungeonObjective(quest with { AwakeningAward = new(job == 9 ? 10 : 9, 0) }, run));
        }
        return Task.CompletedTask;
    }
    private static LocalCharacter WithStage(LocalCharacter c,byte stage)
        =>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=(byte)((stage<<4)|1)}}};
}
