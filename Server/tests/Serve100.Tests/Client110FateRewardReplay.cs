using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FateRulesTests
{
    private static PvfResourceProvider OpenRestored110Pvf() => new(
        Environment.GetEnvironmentVariable("DNF110_FATE_PVF_PATH")!,
        Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? Path.Combine(AppContext.BaseDirectory,"Data","Client110Profile.json"),
        budgetPolicy:ResourceBudgetPolicy.Client110);

    // These MySQL cases use the same immutable PVF snapshot. Every session, database
    // and gameplay document is owned by its individual fixture.
    private static readonly Lazy<LocalFateDefinition> Restored110 = new(() =>
    {
        using var provider=OpenRestored110Pvf();
        var catalog=new LocalFateCatalog(provider);
        Check.Equal(1,catalog.Prepare());
        return catalog.Definition!;
    });

    private static LocalFateDefinition Restored110Definition()=>Restored110.Value;

    private static ICommandExecutor Client110IntroductionOwner(MySqlStateStore store,LocalFateDefinition definition,
        ILocalQuestCatalog quests)
    {
        var towns=new LocalFateTownRoutes(TownEpisodeTests.Catalog(),new Catalog(definition));
        var progression=new LocalGameplayRulesTests.ProgressionCatalog(110);
        var entry=new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),towns,quests,progression:progression);
        return new LocalQuestsExecutor(store,quests,progression,_=>null,entry,towns,clock:()=>FirstDay);
    }

    private static async Task<Fixture> CreateClient110Fixture(LocalFateDefinition definition)
    {
        using var provider=OpenRestored110Pvf();
        var quests=new LocalQuestCatalog(provider){Client110Fate=new Catalog(definition)};
        Check.Equal(2,quests.Prepare([8884,8885]));
        var fixture=await Fixture.Create(definition,introductions:quests);
        try
        {
            await IntroduceClient110(fixture);
            return fixture;
        }
        catch{await fixture.DisposeAsync();throw;}
    }

    private static async Task IntroduceClient110(Fixture fixture)
    {
        var definition=fixture.Definition;
        async Task Quest(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await fixture.Session.SubmitAsync(command);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;
            Check.True(outcome.Result==expected,$"{command.GetType().Name} expected {expected}, got {outcome.Result}: {outcome.Reason}");
        }
        async Task Travel(LocalEntryStatus expected)
        {
            var camp=definition.Town.Camp;
            var change=new LocalTownChangeCommand(camp.Town,0,camp.X,camp.Y,camp.Direction,38,1)
                {NativeNpc=true,TargetNpcId=definition.Town.CampNpc};
            var effect=await fixture.Session.SubmitAsync(change);
            Check.Equal(expected,((LocalEntryOutcome)effect.Outcome!).Status);
        }

        Check.Equal((byte)110,fixture.Character.Level);
        long gold=fixture.Assets.Gold;
        await Travel(LocalEntryStatus.Invalid);
        await Quest(new LocalQuestAcceptCommand(8885),LocalGameplayStatus.Rejected);
        await Quest(new LocalQuestAcceptCommand(8884),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestTriggerCommand(8884,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(8884),LocalGameplayStatus.Completed);
        await Quest(new LocalQuestAcceptCommand(8885),LocalGameplayStatus.Accepted);
        await Quest(new LocalQuestTriggerCommand(8885,0,0),LocalGameplayStatus.Rejected);
        await Travel(LocalEntryStatus.TownAreaChanged);
        await Quest(new LocalQuestTriggerCommand(8885,0,0),LocalGameplayStatus.Progressed);
        await Quest(new LocalQuestCompleteCommand(8885),LocalGameplayStatus.Completed);
        Check.Equal(gold+200,fixture.Assets.Gold);
        Check.True(fixture.Account.Adventure.AccountClearedQuests.IsSupersetOf(new ushort[]{8884,8885}));
    }

    // The authorized grid can change between stages. Walk the frozen edges,
    // keeping the original shop/recovery branch of the zero-entropy opening.
    private static int[] Client110Route(LocalFateLayout layout)
    {
        if((layout.Grid,layout.Preset)==(0,0))return [0,1,4,8,12,14];
        int[] path=new int[6];
        for(int i=1;i<path.Length;i++)path[i]=layout.Nodes[path[i-1]].Next[0];
        Check.Equal(3,layout.Nodes[path[^1]].Type);
        return path;
    }

    private static async Task Client110RewardReplay()
    {
        var definition=Restored110Definition();
        await using var fixture=await CreateClient110Fixture(definition);
        long gold=fixture.Assets.Gold;
        var initial=fixture.Character.Gameplay.Progression;

        var skill=definition.ShopPrices.Keys.First(p=>p.Job==fixture.Character.Job && p.Kind==1);
        var report=new LocalFateAbilityReportCommand(1,checked((uint)skill.Product),
            new PacketWriter().U32(0).U32(1).I32(skill.Product).Bytes().ToImmutableArray());
        var result=new LocalFateResultCommand([1,0,0,0,0,0,0,0]);
        var exit=new LocalFateResultExitCommand(1,2,[1,2,1]);
        await fixture.Expect(report,LocalFateStatus.Rejected);
        await fixture.Enter();
        Check.Equal((byte)110,fixture.Run.RewardLevel);
        await fixture.Expect(new LocalDungeonFreeCardCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonPaidCardCommand(0,[]),LocalFateStatus.Rejected);
        await fixture.Expect(Shop(skill.Product,1,100),LocalFateStatus.Rejected);
        await fixture.Expect(Node(0,14),LocalFateStatus.Rejected);

        var frozen=fixture.Character.Gameplay.Fate.Run!;
        Check.Equal((byte)1,frozen.Client110Tier);
        Check.Equal((0,0),(frozen.Presets[0],frozen.Presets[1]));
        int expectedPoints=0;
        for(int phase=0;phase<5;phase++)
        {
            var layout=definition.Layouts[(frozen.Presets[phase*2],frozen.Presets[phase*2+1])];
            foreach(int node in Client110Route(layout))
            {
                var step=Node(phase,node);
                step=step with {CompleteBody=step.CompleteBody[..19]};
                await fixture.Expect(step,LocalFateStatus.Node);
                if(phase==0 && node==8)
                {
                    long revision=fixture.Character.Revision;
                    await fixture.Expect(report,LocalFateStatus.AbilityReported);
                    await fixture.Expect(report,LocalFateStatus.AbilityReported);
                    await fixture.Expect(report with {ReportedId=report.ReportedId+1},LocalFateStatus.Rejected);
                    await fixture.Expect(Shop(skill.Product,1,99),LocalFateStatus.Rejected);
                    await fixture.Expect(Shop(skill.Product,1,100),LocalFateStatus.Shop);
                    Check.Equal(revision,fixture.Character.Revision);
                    Check.Equal(gold,fixture.Assets.Gold);
                }
                var type=layout.Nodes[node].Type;
                expectedPoints+=definition.Points[type][phase];
                if(type==3)await fixture.Expect(step,LocalFateStatus.NodeReplay);
            }
            var run=fixture.Character.Gameplay.Fate.Run!;
            Check.Equal(Math.Min(definition.PointLimit,expectedPoints),run.EarnedPoints);
            Check.Equal(phase+1,run.CompletedPhases.Count);
            Check.Equal(phase+1,run.PendingRewards.Length);
            Check.True(fixture.Character.Gameplay.Mailbox.Mails.IsEmpty);
            if(phase==0)
            {
                await fixture.Expect(result,LocalFateStatus.Result);
                Check.False(fixture.Character.Gameplay.Fate.Run!.Settled);
                Check.False(fixture.Session.Snapshot.Get<LocalFateState>()!.ResultSent);
                await fixture.Expect(exit,LocalFateStatus.Rejected);
            }
        }
        fixture.Faults.Next=Fault.KnownRollback;
        await fixture.Expect(result,LocalFateStatus.PersistenceFailure);
        Check.True(fixture.Character.Gameplay.Mailbox.Mails.IsEmpty && fixture.Character.Gameplay.Fate.DailyClaims.IsEmpty);
        await fixture.Expect(result,LocalFateStatus.Result);
        Check.True(fixture.Session.Snapshot.Get<LocalFateState>()!.ResultSent);
        var profile=fixture.Character.Gameplay.Fate;
        Check.Equal(1,profile.FullClears);
        Check.Equal(5,profile.DailyClaims.Count);
        Check.Equal(5,profile.Run!.DeliveredRewards.Length);
        Check.Equal(30,profile.Run.CompletedNodes.Count);
        Check.Equal(1,profile.StoryCount);
        var mails=fixture.Character.Gameplay.Mailbox.Mails;
        Check.Equal(5,mails.Length);
        (uint Id,uint Count)[] materials=[(10327281,12),(10327282,12),(10334795,10),(10344910,10),(10345004,36)];
        for(int i=0;i<5;i++)
        {
            var mail=mails.Single(m=>m.DeliveryKey==$"fate:4171:{LocalFateRules.DayKey(FirstDay)}:{i}");
            Check.Equal(2,mail.Attachments.Length);
            var box=mail.Attachments[0].Asset;var material=mail.Attachments[1].Asset;
            Check.Equal((490023499u+(uint)i,1u),(box.Template.TemplateId,box.Count));
            Check.Equal(materials[i],(material.Template.TemplateId,material.Count));
        }
        var ids=mails.SelectMany(m=>m.Attachments).Select(a=>a.Asset.InstanceId).ToHashSet();
        Check.True(ids.Count==10 && !ids.Contains(Guid.Empty));
        long settled=fixture.Character.Revision;
        await fixture.Expect(report,LocalFateStatus.Rejected);
        await fixture.Expect(result,LocalFateStatus.ResultReplay);
        await fixture.Expect(result with {CompleteBody=[2,0,0,0,0,0,0,0]},LocalFateStatus.Rejected);
        Check.Equal(settled,fixture.Character.Revision);
        await fixture.Expect(exit,LocalFateStatus.Returned);
        await fixture.Expect(exit,LocalFateStatus.ReturnReplay);
        Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);

        await using var retry=await Fixture.Create(definition,fixture.Database);
        Check.Equal(profile,retry.Character.Gameplay.Fate);
        await retry.Enter();
        foreach(int node in new[]{0,1,4,8,12,14})await retry.Node(0,node);
        var death=new LocalFateDeathCommand(100,200,0,[100,0,200,0]){Client110=true};
        await retry.Expect(death with {Client110=false},LocalFateStatus.Rejected);
        await retry.Expect(death with {X=101},LocalFateStatus.Rejected);
        await retry.Expect(death,LocalFateStatus.Dead);
        await retry.Expect(death,LocalFateStatus.DeathReplay);
        Check.Equal(0u,retry.Character.Gameplay.Progression.Hp);
        await retry.Expect(report,LocalFateStatus.Rejected);
        await retry.Expect(Node(1,0),LocalFateStatus.Rejected);
        await retry.Expect(result,LocalFateStatus.Result);
        await retry.Expect(result,LocalFateStatus.ResultReplay);
        Check.True(retry.Character.Gameplay.Fate.Run!.DeliveredRewards.IsEmpty);
        await retry.Expect(new LocalFateResultExitCommand(1,1,[1,1,1]),LocalFateStatus.Rejected);
        await retry.Expect(new LocalFateResultExitCommand(1,2,[1,2,0]),LocalFateStatus.Rejected);
        await retry.Expect(new LocalFateResultExitCommand(2,2,[2,2,0]),LocalFateStatus.ResultExitPreview);
        await retry.Expect(new LocalFateResultExitCommand(2,2,[2,2,1]),LocalFateStatus.ResultExitPreview);
        await retry.Expect(exit,LocalFateStatus.Returned);
        await retry.Expect(exit,LocalFateStatus.ReturnReplay);
        var durable=await retry.Store.ReadLocalEntryAsync(retry.Account.OwnerGuid,retry.Account.Epoch,default);
        var saved=durable.Selected!;
        Check.Equal(LocalDungeonPhase.Idle,retry.Run.Phase);
        Check.Equal(definition.Town.Camp,LocalTownRules.Point(saved));
        Check.True(saved.Gameplay.Fate.Run is {Dead:true,Settled:true,CompletedPhases.Count:1});
        Check.Equal(initial,saved.Gameplay.Progression);
        Check.Equal(1,saved.Gameplay.Fate.FullClears);
        Check.True(saved.Gameplay.Fate.DailyClaims.SetEquals(profile.DailyClaims));
        Check.Equal(5,saved.Gameplay.Mailbox.Mails.Length);
        var attachments=saved.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).ToArray();
        Check.True(ids.SetEquals(attachments.Select(a=>a.Asset.InstanceId)));
        var assets=await retry.Store.ReadAssetsAsync(durable,default);
        Check.Equal(gold,assets.Gold);
        var claimIds=attachments.Select(a=>a.ClaimId).ToImmutableArray();
        var transfer=LocalMailboxRules.ClaimIntoInventory(durable,assets,claimIds);
        var claimed=saved with {Gameplay=saved.Gameplay with {Mailbox=transfer.Claim.Mailbox}};
        using(var write=await retry.Store.PrepareGameplayChangeAsync(durable,assets,claimed,transfer.Assets,default))write.Commit();
        await using var restored=await Fixture.Create(definition,fixture.Database);
        Check.True(restored.Character.Gameplay.Mailbox.Mails.All(m=>m.FullyClaimed));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(restored.Account,restored.Assets,claimIds));
        foreach(var item in attachments.Select(a=>a.Asset))
        {
            var current=restored.Assets.Items.Single(a=>a.InstanceId==item.InstanceId);
            Check.Equal((item.Template.TemplateId,item.Count),(current.Template.TemplateId,current.Count));
        }
        Check.Equal(gold,restored.Assets.Gold);
    }

    private static async Task Client110TierRewardReplay()
    {
        var definition=Restored110Definition();
        var result=new LocalFateResultCommand([1,0,0,0,0,0,0,0]);
        string day=LocalFateRules.DayKey(FirstDay);

        async Task Raise(Fixture f,int rank,int times)
        {
            for(int i=0;i<times;i++)
            {
                var add=Rank(4,rank,$"110-sin-{rank}-{i}");
                await f.Expect(add with {CompleteBody=add.CompleteBody[..12]},LocalFateStatus.Rank);
            }
        }
        async Task Clear(Fixture f,byte tier)
        {
            Check.Equal((tier-1)*30000,LocalFateRules.SinSpent(f.Character.Gameplay.Fate,definition));
            await f.Enter();
            var frozen=f.Character.Gameplay.Fate.Run!;
            Check.Equal(tier,frozen.Client110Tier);
            await f.Expect(Rank(6,0,"cannot-reset-inside"),LocalFateStatus.Rejected);
            int elites=0;
            for(int phase=0;phase<5;phase++)
            {
                var layout=definition.Layouts[(frozen.Presets[phase*2],frozen.Presets[phase*2+1])];
                foreach(int id in Client110Route(layout))
                {
                    var node=Node(phase,id);
                    await f.Expect(node with {CompleteBody=node.CompleteBody[..19]},LocalFateStatus.Node);
                    if(layout.Nodes[id].Type==4)elites++;
                }
            }
            Check.True(elites>=(tier==3?5:tier+1));
            var run=f.Character.Gameplay.Fate.Run!;
            Check.Equal(5,run.CompletedPhases.Count);
            Check.Equal(tier,run.Client110Tier);
            Check.True(frozen.Presets.SequenceEqual(run.Presets));
        }
        Guid Bonus(Fixture f,int tier,uint id,uint count)
        {
            var mail=f.Character.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey==$"fate:4171:{day}:tier:{tier}");
            var item=mail.Attachments.Single().Asset;
            Check.Equal((id,count),(item.Template.TemplateId,item.Count));
            Check.True(item.InstanceId!=Guid.Empty);
            return item.InstanceId;
        }

        await using var first=await CreateClient110Fixture(definition);
        await Clear(first,1);
        await first.Expect(result,LocalFateStatus.Result);
        Check.Equal(5,first.Character.Gameplay.Mailbox.Mails.Length);

        // Reconnect after the normal clear and unlock the challenge by spending
        // exactly 30,000 sin points using the two 3,000-per-rank tracks.
        await using var challenge=await Fixture.Create(definition,first.Database);
        await Raise(challenge,2,5);await Raise(challenge,3,5);
        await Clear(challenge,2);
        challenge.Faults.Next=Fault.KnownRollback;
        await challenge.Expect(result,LocalFateStatus.PersistenceFailure);
        Check.Equal(5,challenge.Character.Gameplay.Mailbox.Mails.Length);
        Check.False(challenge.Character.Gameplay.Fate.Run!.Settled);
        Check.False(challenge.Character.Gameplay.Mailbox.DeliveryReceipts.ContainsKey($"fate:4171:{day}:tier:2"));
        await challenge.Expect(result,LocalFateStatus.Result);
        await challenge.Expect(result,LocalFateStatus.ResultReplay);
        Check.Equal(6,challenge.Character.Gameplay.Mailbox.Mails.Length);
        var bonus=Bonus(challenge,2,10345004,18);
        Check.True(challenge.Character.Gameplay.Fate.Run!.DeliveredRewards.IsEmpty);

        await using var extreme=await Fixture.Create(definition,first.Database);
        await Raise(extreme,1,5);await Raise(extreme,4,1);await Raise(extreme,6,3);
        await Clear(extreme,3);
        await extreme.Expect(result,LocalFateStatus.Result);
        Check.Equal(7,extreme.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(bonus,Bonus(extreme,2,10345004,18));
        var crystal=Bonus(extreme,3,10336286,1);
        var ids=extreme.Character.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Select(a=>a.Asset.InstanceId).ToHashSet();
        Check.True(ids.Count==12 && !ids.Contains(Guid.Empty));

        await using var retry=await Fixture.Create(definition,first.Database);
        await Clear(retry,3);
        await retry.Expect(result,LocalFateStatus.Result);
        Check.Equal(4,retry.Character.Gameplay.Fate.FullClears);
        Check.Equal(5,retry.Character.Gameplay.Fate.DailyClaims.Count);
        Check.Equal(7,retry.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(bonus,Bonus(retry,2,10345004,18));
        Check.Equal(crystal,Bonus(retry,3,10336286,1));
        Check.True(ids.SetEquals(retry.Character.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Select(a=>a.Asset.InstanceId)));
    }
}
