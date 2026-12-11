using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangEntryTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Actual Weiyang admission freezes exact compass fatigue power and permanent run proof",Admission);}
    private static Task Admission()
    {
        string resourceRoot=string.IsNullOrWhiteSpace(Program.ExternalFixtures)?Path.Combine(Program.Root,"Data/Pvf"):Program.ExternalFixtures;
        using var provider=new PvfResourceProvider(Path.Combine(resourceRoot,"Script.pvf"),Path.Combine(resourceRoot,"Client100Profile.json"));
        var dungeons=new LocalWeiyangDungeonCatalog(provider);var odd=new LocalWeiyangOddCatalog(provider);
        var templates=new LocalWeiyangAssetCatalog(provider,odd,dungeons);templates.Prepare();
        var runtime=new LocalWeiyangRuntimeCatalog(provider,dungeons);runtime.Prepare();
        var owner=Guid.NewGuid();var time=new DateTimeOffset(2026,11,11,0,0,0,TimeSpan.Zero);
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100},
            Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8718,1)}};
        var character=new LocalCharacter(1,0,"未央入场",0,100,0,5,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64))
            {Gameplay=profile};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var compass=NewCompass(490015175);
        var before=new LocalAssetsSnapshot(owner,1,1,5,[]){Items=[compass]};
        var body=new byte[18];body[13]=2;BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(14),0);
        var immutable=ImmutableArray.Create(body);Guid id=Guid.NewGuid();
        var plan=LocalWeiyangEntryRules.Plan(account,before,0,immutable,dungeons,runtime,odd,templates,id,1,time,_=>0);
        Check.Equal((ushort)156,plan.Character.Gameplay.Progression.Fatigue);Check.True(plan.Assets.Items.IsEmpty);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangPartyEntryRules.RequirePartyTicket(plan.Entry.RunPlan,2));
        var partyCompass=NewCompass(490015178); // Registered first-floor party compass in the actual PVF.
        var partyPlan=LocalWeiyangEntryRules.Plan(account,before with {Items=[partyCompass]},0,immutable,dungeons,runtime,odd,
            templates,Guid.NewGuid(),1,time,_=>0).Entry.RunPlan;
        LocalWeiyangPartyEntryRules.RequirePartyTicket(partyPlan,2);
        LocalWeiyangPartyEntryRules.RequirePartyTicket(partyPlan,4);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangPartyEntryRules.RequirePartyTicket(partyPlan,5));
        Check.Equal(0,plan.Entry.VirtualOddPower);Check.Equal(compass.InstanceId,plan.Entry.Compass.InstanceId);
        Check.Equal(0L,plan.Receipt.Revision);Check.True(plan.Receipt.Grants.IsEmpty);
        LocalWeiyangEntryRules.Validate(account,before,plan,dungeons,runtime,odd,templates);
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,LocalWeiyangAssetRules.Restore(before,plan.Assets));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Validate(account,before,plan with {Assets=plan.Assets with {Gold=1}},dungeons,runtime,odd,templates));
        var changed=before with {Items=[compass with {InstanceId=Guid.NewGuid()}]};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Validate(account,changed,plan,dungeons,runtime,odd,templates));
        var saved=plan.Assets with {Revision=6,AccountRevision=1,Receipts=plan.Assets.Receipts.SetItem(plan.Receipt.Key,plan.Receipt with {Revision=6})};
        var committed=LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,saved);
        var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Loading,246,[plan.Entry.RunPlan.Definition.Id],plan.Entry.RunPlan.Definition,1)
            {RunId=id,WeiyangEntry=plan.Entry,Room=plan.Entry.RunPlan.Definition.Start};
        var receipt=LocalWeiyangEntryRules.RequireCommitted(committed,saved,run);
        Check.Equal(id,receipt.RunId);Check.Equal(compass.InstanceId,receipt.Compass.InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.RequireCommitted(committed,saved with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty},run));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.RequireCommitted(committed,saved,run with {RunId=Guid.NewGuid()}));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.RequireCommitted(committed,saved,run with {Definition=run.Definition! with {DisableDrops=true}}));
        var oneCharacter=character with {Gameplay=profile with {Progression=profile.Progression with {Fatigue=1}}};
        var oneAccount=account with {Selected=oneCharacter,Characters=[oneCharacter]};
        Check.Equal((ushort)1,LocalWeiyangEntryRules.Plan(oneAccount,before,0,immutable,dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0).Character.Gameplay.Progression.Fatigue);
        var zeroCharacter=character with {Gameplay=profile with {Progression=profile.Progression with {Fatigue=0,FatigueDay=LocalProgressionRules.DayKey(time)}}};
        var zeroAccount=account with {Selected=zeroCharacter,Characters=[zeroCharacter]};
        Check.Equal((ushort)0,LocalWeiyangEntryRules.Plan(zeroAccount,before,0,immutable,dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0).Character.Gameplay.Progression.Fatigue);
        var trial=NewCompass(490016481);
        var fusedTrialState=trial.Attributes.WeiyangCompass! with {Native10=1,NormalMonsterCount=1};
        var fusedTrial=trial with {Attributes=trial.Attributes with {WeiyangCompass=fusedTrialState}};
        var beforeTrial=before with {Items=[fusedTrial]};
        var trialPlan=LocalWeiyangEntryRules.Plan(account,beforeTrial,0,immutable,dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0);
        Check.True(trialPlan.Entry.RunPlan.DynamicSpawns.IsEmpty);
        Check.True(trialPlan.Assets.Items.IsEmpty);
        Check.Equal((ushort)156,trialPlan.Character.Gameplay.Progression.Fatigue);
        Check.Equal(fusedTrialState,trialPlan.Entry.Compass.Attributes.WeiyangCompass);
        LocalWeiyangEntryRules.Validate(account,beforeTrial,trialPlan,dungeons,runtime,odd,templates);
        var high=NewCompass(dungeons.GetFloor(18)!.Compasses[0].ItemId);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Plan(account,before with {Items=[high]},0,immutable,dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Plan(account,before with {Items=[compass with {Attributes=compass.Attributes with {Locked=true}}]},0,immutable,dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Plan(account,before,0,immutable.SetItem(13,0),dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryRules.Plan(account,before,0,immutable.SetItem(13,1),dungeons,runtime,odd,templates,Guid.NewGuid(),1,time,_=>0));
        return Task.CompletedTask;

        LocalItemAsset NewCompass(uint template)
        {
            var generated=LocalWeiyangCompassPlanner.Generate(dungeons,template,_=>0);
            return new(Guid.NewGuid(),templates.Get(template)!,1,48,0,new(0,0){WeiyangCompass=generated.State},ImmutableArray.Create(new byte[119]),[]);
        }
    }
}
