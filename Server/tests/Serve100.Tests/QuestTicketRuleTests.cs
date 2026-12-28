using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class QuestTicketRuleTests
{
    private static readonly SkillCatalog Skills=new();
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B135 quest ticket preview rejects a closed expansion slot",
            ()=>TicketSlot(120,LocalQuestTicketStatus.Rejected));
        yield return("110CN B135 quest ticket direct use refuses a closed expansion slot",
            ()=>TicketSlot(120,LocalQuestTicketStatus.Rejected,use:true));
        yield return("110CN B135 quest ticket preview skips opaque stock before a usable duplicate",
            ()=>TicketSlot(66,LocalQuestTicketStatus.Preview,opaqueFirst:true));
        yield return("110CN B135 quest ticket preview accepts a usable quick slot without spending it",
            ()=>TicketSlot(3,LocalQuestTicketStatus.Preview));
        yield return("110CN B134 quest ticket rejects an unfinished external prerequisite above its level cap",
            ()=>OutsideLevel(51,false));
        yield return("110CN B134 quest ticket may substitute at the external prerequisite level cap",
            ()=>OutsideLevel(50,false));
        yield return("110CN B134 quest ticket respects an already cleared prerequisite after leveling",
            ()=>OutsideLevel(51,true));
        yield return("110CN B113 quest ticket historical fixed stamp honors disabled fixed deadlines",
            ()=>TicketLifetime(relative:false,disableAll:false,allowed:true));
        yield return("110CN B113 quest ticket historical period honors disabled item lifetimes",
            ()=>TicketLifetime(relative:true,disableAll:true,allowed:true));
        yield return("110CN B113 quest ticket fixed-only exemption leaves relative deadlines active",
            ()=>TicketLifetime(relative:true,disableAll:false,allowed:false));
        yield return("Quest ticket explicit targets include current-level unaccepted quests and preserve unrelated facts",ExplicitTargets);
        yield return("Quest ticket ordered trees preserve saved question answers and reject collisions",Choices);
        yield return("Quest ticket family rewards grant only declared gold or matching titles without filtering clear facts",Rewards);
        yield return("Quest ticket epic QA bounds and fixed GM90 scope cannot clear later mainline",LevelBounds);
        yield return("Quest ticket awakening requires ordered stages and applies free skills and quest SP effects",Awakening);
        yield return("Quest ticket unsupported exact targets reject atomically while broad targets remain bounded",Unsupported);
        yield return("Equipment slot manual candidates preserve level prerequisite branch collision and unsupported boundaries",SlotCandidates);
        yield return("Quest ticket item candidates qualify the owned source and skip cascades",OwnedCandidates);
        yield return("DPL upper coupon restores only the retired upper-stage endpoint and functional scroll",DplUpper);
        yield return("Verified all-quest ticket clears chained chapters whose prerequisites it also clears",AllTicketsSweepOwnPrerequisites);
        yield return("Quest ticket source qualification delegates expiry checks to LocalFixedExpirationPolicy",ExpirationPolicyDelegation);
        yield return("All-quest tickets defer all awakening awards, clear out-of-order 2nd awakening & 12313/6413, and cover realization",AllQuestTicketsDeferAwakeningAwardsAndIncludeRealization);
        yield return("Automatic awakening recovery repairs missing 12313/6413 for any all-quest ticket save without duplicate refund",LegacyAllQuestTicketAutoRecoveryWithout10319239Cooldown);
    }

    private static LocalCharacter Character(byte level=100,byte packed=1)=>new(1,0,"TICKET",0,level,1,0,
        new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([],new(0,100,25,packed,156,156,0,100,100),LocalQuestState.Empty,true)};
    private static LocalQuestTicketDefinition Ticket(LocalQuestTicketKind kind,params uint[] args)=>new(123,kind,Hash,1,255,
        ushort.MaxValue,["village"],1000,args.ToImmutableArray(),false,kind==LocalQuestTicketKind.AnyQuest?130u:77u);
    private static LocalQuestTicketQuestDefinition Quest(ushort id,byte level=20,string grade="side")=>
        new(id,Hash,level,255,-1,-1,-1,grade,0,[],[],[],[],[],[]){ObjectiveType="unimplemented combat",RewardType="item"};
    private static LocalQuestTicketCompletion Complete(LocalCharacter c,LocalQuestTicketDefinition t,params LocalQuestTicketQuestDefinition[] q)=>
        LocalQuestTicketRules.Complete(c,t,q.ToImmutableArray(),Skills);

    private sealed class VisibilityCatalog(params LocalQuestTicketQuestDefinition[] rows):ILocalQuestTicketCatalog
    {public ImmutableArray<LocalQuestTicketQuestDefinition> TicketQuests=>rows.ToImmutableArray();}
    private static Task ExpirationPolicyDelegation()
    {
        var ticket=Ticket(LocalQuestTicketKind.AnyQuest,5000);
        var character=Character();
        var template=new LocalItemTemplate(ticket.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,ResourceExpiration=1000};
        var raw=new byte[119];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56,4),1000);
        var expiredSource=new LocalItemAsset(Guid.NewGuid(),template,1,0,65,new(0,0){ExpiresAt=1000},raw.ToImmutableArray(),[]);
        const long nowMs=2_000_000;
        bool prevFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool prevAll=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=false;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
            Check.Throws<InvalidDataException>(()=>LocalQuestTicketExecutor.QualifySource(character,expiredSource,ticket,nowMs));

            LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            LocalQuestTicketExecutor.QualifySource(character,expiredSource,ticket,nowMs);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=prevFixed;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=prevAll;
        }
        return Task.CompletedTask;
    }

    private static Task OutsideLevel(byte level,bool previouslyCleared)
    {
        var outside=Quest(1000,10,"epic") with {MaximumLevel=50};
        var target=Quest(676,40) with {Required=[[1000]]};
        var ticket=Ticket(LocalQuestTicketKind.AnyQuest,target.Id);
        var actor=Character(level);
        if(previouslyCleared)
        {
            var quests=actor.Gameplay.Quests;
            actor=actor with {Gameplay=actor.Gameplay with {Quests=quests with {Cleared=quests.Cleared.Add(outside.Id,1)}}};
        }
        if(!previouslyCleared&&level>outside.MaximumLevel)
            Check.Throws<InvalidDataException>(()=>Complete(actor,ticket,target,outside));
        else
        {
            var result=Complete(actor,ticket,target,outside);
            Check.True(result.Completed.SequenceEqual(new[]{target.Id}));
            Check.Equal(previouslyCleared,result.Character.Gameplay.Quests.Cleared.ContainsKey(outside.Id));
        }
        return Task.CompletedTask;
    }

    private sealed class TicketItems(LocalItemTemplate template):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
    }
    private static async Task TicketSlot(ushort slot,LocalQuestTicketStatus expected,bool use=false,bool opaqueFirst=false)
    {
        var ticket=Ticket(LocalQuestTicketKind.Quest);
        var actor=Character() with {Revision=1};
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount,owner,1,LocalEntryPhase.TownReady,[actor],actor);
        var template=new LocalItemTemplate(ticket.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true};
        var source=new LocalItemAsset(Guid.NewGuid(),template,1,0,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]){Items=[source],BagExpansion=0};
        if(opaqueFirst)
        {
            var opaque=source with {InstanceId=Guid.NewGuid(),Slot=65,Raw119=source.Raw119.SetItem(41,1)};
            assets=assets with {Items=[opaque,source]};
        }
        LocalAssetsRules.Validate(assets,account);
        var store=new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(account,assets);
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
            .Add(typeof(LocalAssetsSnapshot),assets);
        var executor=new LocalQuestTicketExecutor(store,id=>id==ticket.TemplateId?ticket:null,
            new VisibilityCatalog(Quest(5000)),Skills,new LocalGameplayRulesTests.ProgressionCatalog(),
            new TicketItems(template),new ExperienceItemProtocolTests.Towns(),new FoundationExecutor());
        SessionCommand command=use?new LocalQuestTicketCommand(slot,0,0,ticket.NativeAction,0,0,1)
            :new LocalQuestTicketPreviewCommand(ticket.TemplateId);
        var effect=await executor.ExecuteAsync(command,new CommandContext(owner,new(true,0,null,modules)),default);
        using var prepared=effect.Prepared;
        Check.True(prepared is null);
        Check.Equal(expected,((LocalQuestTicketOutcome)effect.Outcome!).Result);
        Check.True(ReferenceEquals(assets,store.CurrentAssets));
    }

    private static Task TicketLifetime(bool relative,bool disableAll,bool allowed)
    {
        var ticket=Ticket(LocalQuestTicketKind.AnyQuest,5000);
        var template=new LocalItemTemplate(ticket.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,RelativeLifetimeSeconds=relative?3600u:0u,ResourceExpiration=relative?null:100000};
        var raw=new byte[119];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),100000);
        var source=new LocalItemAsset(Guid.NewGuid(),template,1,0,65,new(0,0,ExpiresAt:100000),raw.ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[source]};
        var catalog=new VisibilityCatalog(Quest(5000));
        var actor=Character();
        bool fixedBefore=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool allBefore=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=disableAll;
            Check.Equal(allowed,LocalQuestTicketRules.ItemCandidates(actor,catalog,assets,_=>ticket).Contains((ushort)5000));
            if(allowed)LocalQuestTicketExecutor.QualifySource(actor,source,ticket,100000000);
            else Check.Throws<InvalidDataException>(()=>LocalQuestTicketExecutor.QualifySource(actor,source,ticket,100000000));
            LocalQuestTicketExecutor.QualifySource(actor,source,ticket,99999999);
            return Task.CompletedTask;
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedBefore;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allBefore;
        }
    }
    private static Task OwnedCandidates()
    {
        var ticket=Ticket(LocalQuestTicketKind.AnyQuest,5000) with {MinimumLevel=90};
        var quest=Quest(5000) with {CascadeClear=[5001]};
        var catalog=new VisibilityCatalog(quest,Quest(5001));
        var character=Character();
        var source=new LocalItemAsset(Guid.NewGuid(),new(ticket.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,90,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true},1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[source]};
        IEnumerable<ushort> Candidates(LocalCharacter c,LocalAssetsSnapshot a,LocalQuestTicketDefinition? definition)
            =>LocalQuestTicketRules.ItemCandidates(c,catalog,a,_=>definition);
        Check.True(Candidates(character,assets,ticket).SequenceEqual(new ushort[]{5000}));
        Check.True(character.Gameplay.Quests.Cleared.IsEmpty);
        Check.True(!Candidates(character,assets,ticket with {ResourceHash=new string('F',64)}).Any());
        Check.True(!Candidates(character,assets with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},ticket).Any());
        Check.True(!Candidates(character,assets with {Items=[source with {Attributes=source.Attributes with {ExpiresAt=1}}]},ticket).Any());
        Check.True(!Candidates(Character(89),assets,ticket).Any());
        Check.True(!Candidates(Complete(character,ticket,quest,Quest(5001)).Character,assets,ticket).Any());
        return Task.CompletedTask;
    }
    private static Task DplUpper()
    {
        var q=Quest(6413,100,"achievement") with {LegacyUpperAwakening=true,AdvancementChain=4,
            Required=[[6412]],Collisions=[12313],ProhibitedFlags=["exposed by npc"],Rewards=[new(10313702,1)]};
        var ticket=Ticket(LocalQuestTicketKind.AnyQuest,6410,6411,6412,6413) with {TemplateId=490016791,MinimumLevel=100};
        var c=Character(100,0x21);var result=Complete(c,ticket,q);
        Check.True(result.Completed.SequenceEqual(new ushort[]{6413}));
        Check.Equal(new LocalQuestItemRequirement(10313702,1),result.FunctionalItems.Single());
        Check.True(result.Titles.IsEmpty);Check.Equal(0L,result.Gold);Check.Equal(c.Gameplay.Progression,result.Character.Gameplay.Progression);
        var catalog=new VisibilityCatalog(q);
        Check.True(!LocalQuestTicketRules.DplCandidates(c,catalog).Any(),"The retired upper-stage alias requires a usable coupon");
        var coupon=new LocalItemAsset(Guid.NewGuid(),new(490016791,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true},1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var held=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]){Items=[coupon]};
        Check.True(LocalQuestTicketRules.DplCandidates(c,catalog,held).SequenceEqual(new ushort[]{6413}));
        Check.True(!LocalQuestTicketRules.DplCandidates(result.Character,catalog,held).Any());
        Check.Throws<InvalidDataException>(()=>Complete(result.Character,ticket,q));
        foreach(var actor in new[]{Character(99,0x21),Character(100,1),Character(100,0x11),Character(100,0x31),
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(12313,1)}}},
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Add(12313,new(Hash,[1],ImmutableHashSet<string>.Empty))}}}})
        {
            Check.Throws<InvalidDataException>(()=>Complete(actor,ticket,q));
            Check.True(!LocalQuestTicketRules.DplCandidates(actor,catalog,held).Any());
        }
        Check.Throws<InvalidDataException>(()=>Complete(c,ticket,q with {LegacyUpperAwakening=false}));
        Check.Throws<InvalidDataException>(()=>Complete(c,ticket with {TemplateId=123},q));
        Check.Throws<InvalidDataException>(()=>Complete(c,ticket with {Arguments=[6413]},q));
        Check.Throws<InvalidDataException>(()=>Complete(c,ticket,q with {ProhibitedFlags=["account quest"]}));
        Check.Throws<InvalidDataException>(()=>Complete(c,ticket,q,Quest(6412,100) with {UnsupportedReason="unverified restored resource"}));
        return Task.CompletedTask;
    }
    private static Task SlotCandidates()
    {
        var first=Quest(674,60) with {EquipmentSlotQuest=true};
        var second=Quest(649,60) with {EquipmentSlotQuest=true,RewardType="slot expansion",RewardArguments=[0],Required=[[674]]};
        var c=Character(60);
        ushort[] Visible(LocalCharacter character,params LocalQuestTicketQuestDefinition[] rows)=>
            LocalQuestTicketRules.EquipmentSlotCandidates(character,new VisibilityCatalog(rows)).Order().ToArray();
        Check.True(Visible(c,first,second,Quest(999)).SequenceEqual(new ushort[]{674}));
        Check.True(Visible(Character(59),first,second).Length==0);
        Check.True(Visible(c with {Gameplay=c.Gameplay with {Initialized=false}},first).Length==0);
        var passed=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(674,1)}}};
        Check.True(Visible(passed,first,second).SequenceEqual(new ushort[]{649}));
        foreach(var rejected in new[]{first with {UnsupportedReason="unsupported"},first with {ProhibitedFlags=["account quest"]},
            first with {Job=1},first with {Grow=2},first with {GrowNumber=1},first with {MaximumLevel=59},
            first with {NonTargets=[new(0,1,0)]},first with {Targets=[new(1,-1,-1)]},first with {Answers=[(999,0)]},
            first with {Collisions=[674]},first with {Parent=999},first with {Children=[999]},first with {ConditionQuestHide=[999]},
            first with {AdvancementChain=1},first with {RewardType="unknown"}})
            Check.True(Visible(passed,rejected with {Id=700}).Length==0);
        var complete=Complete(c,Ticket(LocalQuestTicketKind.AnyQuest,674,649),first,second);
        Check.True(Visible(complete.Character,first,second).Length==0);
        Check.True(c.Gameplay.Quests.Cleared.IsEmpty&&c.Gameplay.Quests.Active.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task ExplicitTargets()
    {
        var c=Character(60);var q=Quest(649,60) with {RewardRows=[new(new(40001,2))],GoldAward=999};
        var old=Quest(674,60);q=q with {Required=[[674]]};
        c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(999,new(Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var result=Complete(c,Ticket(LocalQuestTicketKind.AnyQuest,649,674,8725),q,old,Quest(650,60));
        Check.True(result.Completed.SequenceEqual(new ushort[]{649,674}));Check.Equal(0L,result.Gold);Check.True(result.Titles.IsEmpty);
        Check.True(result.Character.Gameplay.Quests.Active.ContainsKey(999));Check.True(!result.Character.Gameplay.Quests.Cleared.ContainsKey(650));
        Check.True(!c.Gameplay.Quests.Cleared.ContainsKey(649));Check.Equal(c.Gameplay.Progression,result.Character.Gameplay.Progression);
        Check.Throws<InvalidDataException>(()=>Complete(result.Character,Ticket(LocalQuestTicketKind.AnyQuest,649,674,8725),q,old));
        Check.Throws<InvalidDataException>(()=>Complete(Character(59),Ticket(LocalQuestTicketKind.AnyQuest,649),q));
        var outside=Quest(1000,10,"epic");var exact=Quest(676,60) with {Required=[[1000]]};
        result=Complete(c,Ticket(LocalQuestTicketKind.AnyQuest,676),exact,outside);
        Check.True(result.Completed.SequenceEqual(new ushort[]{676}));Check.True(!result.Character.Gameplay.Quests.Cleared.ContainsKey(1000));
        result=Complete(c,Ticket(LocalQuestTicketKind.AnyQuest,678),Quest(677,60) with {Children=[678]},Quest(678,60) with {Parent=677});
        Check.True(result.Completed.SequenceEqual(new ushort[]{678}));Check.True(!result.Character.Gameplay.Quests.Cleared.ContainsKey(677));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.AnyQuest,680),Quest(680) with {GrowNumber=1}));
        return Task.CompletedTask;
    }

    private static Task Choices()
    {
        var parent=Quest(10) with {Children=[11,12]};
        var question=Quest(11) with {Parent=10,ObjectiveType="question",QuestionChoices=2};
        var child=Quest(12) with {Parent=10,Answers=[(11,1)],Required=[[11]],Collisions=[13]};
        var c=Character();c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(11,new(Hash,[1],ImmutableHashSet<string>.Empty,1))}}};
        var result=Complete(c,Ticket(LocalQuestTicketKind.Quest),parent,question,child);
        Check.True(result.Completed.SequenceEqual(new ushort[]{10,11,12}));Check.Equal((byte)2,result.Character.Gameplay.Quests.Cleared[11]);
        Check.True(result.Character.Gameplay.Quests.Active.IsEmpty);
        var collision=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(13,1)}}};
        Check.Throws<InvalidDataException>(()=>Complete(collision,Ticket(LocalQuestTicketKind.Quest),parent,question,child));
        Check.True(collision.Gameplay.Quests.Active.ContainsKey(11));
        var first=Complete(Character(),Ticket(LocalQuestTicketKind.Quest),Quest(15) with {ObjectiveType="question",QuestionChoices=2});
        Check.Equal((byte)1,first.Character.Gameplay.Quests.Cleared[15]);
        return Task.CompletedTask;
    }

    private static Task Rewards()
    {
        var side=Quest(20) with {GoldAward=75,RewardRows=[new(new(40001,2))],TitleRewards=[40001]};
        var result=Complete(Character(),Ticket(LocalQuestTicketKind.Quest),side);
        Check.Equal(75L,result.Gold);Check.True(result.Titles.IsEmpty);
        var achievement=side with {Grade="achievement",RewardRows=[new(new(40001,2),0,1),new(new(40001,50),1,1),new(new(40002,9)),new(new(40003,9),0,2)],TitleRewards=[40001,40003]};
        foreach(var kind in new[]{LocalQuestTicketKind.Achievement,LocalQuestTicketKind.Side})
        {
            result=Complete(Character(),Ticket(kind),achievement,Quest(21,20,"achievement"));
            Check.Equal(0L,result.Gold);Check.Equal(new LocalQuestItemRequirement(40001,2),result.Titles.Single());
            Check.True(result.Character.Gameplay.Quests.Cleared.ContainsKey(21),"Achievement without a title is still cleared");
            result=Complete(Character(),Ticket(kind),side with {Id=25},Quest(26),
                Quest(27,50,"achievement") with {AdvancementChain=2,AwakeningAward=new(0,1,1)},
                Quest(28) with {SkillEffects=[new(0,50,true,false)]},
                Quest(29) with {RewardType="slot expansion",RewardArguments=[2]});
            Check.True(result.Completed.SequenceEqual(new ushort[]{25,26}),"Title-only policy clears side quests without retaining awakening, skill or slot rewards");
            Check.Equal(new LocalQuestItemRequirement(40001,2),result.Titles.Single());Check.Equal(0L,result.Gold);
            Check.Equal((byte)1,result.Character.Gameplay.Progression.GrowType);Check.Equal((ushort)100,result.Character.Gameplay.Progression.Sp);
            Check.True(result.Character.Gameplay.Skills.IsEmpty);
        }
        result=Complete(Character(),Ticket(LocalQuestTicketKind.All) with {TemplateId=490021624},achievement,Quest(22,20,"epic"),
            Quest(23,20,"normal"),side with {Id=24},Quest(30,20,"special"),Quest(31) with {ProhibitedFlags=["account quest"]});
        Check.True(result.Completed.SequenceEqual(new ushort[]{20,22,23,24}));Check.True(result.Titles.IsEmpty);Check.Equal(0L,result.Gold);
        return Task.CompletedTask;
    }

    private static Task LevelBounds()
    {
        LocalQuestTicketQuestDefinition[] quests=[Quest(15,15,"epic"),Quest(49,49,"epic"),Quest(74,74,"epic"),Quest(75,75,"epic"),Quest(90,90,"epic"),Quest(91,91,"epic")];
        foreach(var row in new[]{(Bound:15u,Expected:new ushort[]{15}),(Bound:49u,Expected:new ushort[]{15,49}),
            (Bound:75u,Expected:new ushort[]{15,49,74}),(Bound:90u,Expected:new ushort[]{15,49,74,75,90})})
            Check.True(Complete(Character(),Ticket(LocalQuestTicketKind.Epic,row.Bound),quests).Completed.SequenceEqual(row.Expected));
        Check.True(Complete(Character(),Ticket(LocalQuestTicketKind.Gm),quests).Completed.SequenceEqual(new ushort[]{15,49,74,75,90}));
        var parent=Quest(200,49,"epic") with {Children=[201]};
        var child=Quest(201,50,"sub") with {Parent=200};
        var bounded=Complete(Character(),Ticket(LocalQuestTicketKind.Epic,49),Quest(15,15,"epic"),parent,child);
        Check.True(bounded.Completed.SequenceEqual(new ushort[]{15}),"An over-bound child must leave the entire parent tree unfinished");
        bounded=Complete(Character(),Ticket(LocalQuestTicketKind.Gm),Quest(15,15,"epic"),parent with {MinimumLevel=90},child with {MinimumLevel=91});
        Check.True(bounded.Completed.SequenceEqual(new ushort[]{15}));
        return Task.CompletedTask;
    }

    private static Task Awakening()
    {
        var c=Character(50);
        for(byte stage=1;stage<=3;stage++)
        {
            c=c with {Level=(byte)(stage==1?50:stage==2?75:100)};
            var q=Quest((ushort)(30+stage),(byte)(stage==1?50:stage==2?75:100),"achievement") with
                {Job=0,Grow=1,GrowNumber=0,AdvancementChain=stage+1,AwakeningAward=new(0,1,stage),Required=[[3000]]};
            var kind=stage==1?LocalQuestTicketKind.FirstAwakening:stage==2?LocalQuestTicketKind.SecondAwakening:LocalQuestTicketKind.ThirdAwakening;
            var result=Complete(c,Ticket(kind),q,Quest(3000,10,"epic"));c=result.Character;
            Check.Equal((byte)(1|(stage<<4)),c.Gameplay.Progression.GrowType);
            Check.True(c.Gameplay.Skills.Any(s=>s.Id==100+stage&&s.Level==1));Check.Equal((ushort)100,c.Gameplay.Progression.Sp);
            Check.True(!c.Gameplay.Quests.Cleared.ContainsKey(3000),"Awakening ticket must not invent an outside mainline completion");
            Check.Throws<InvalidDataException>(()=>Complete(c,Ticket(kind),q));
        }
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.SecondAwakening),Quest(40) with {AdvancementChain=3,AwakeningAward=new(0,1,2)}));
        Check.Throws<InvalidDataException>(()=>Complete(Character(49),Ticket(LocalQuestTicketKind.FirstAwakening),Quest(41) with {AdvancementChain=2,AwakeningAward=new(0,1,1)}));
        Check.Throws<InvalidDataException>(()=>Complete(Character(50,0),Ticket(LocalQuestTicketKind.FirstAwakening),Quest(41) with {AdvancementChain=2,AwakeningAward=new(0,1,1)}));
        var paid=Character();paid=paid with {Gameplay=paid.Gameplay with {Skills=[new(50,2,102)]}};
        var discount=Quest(71) with {SkillEffects=[new(0,50,true,false)],CascadeClear=[72]};
        var effects=Complete(paid,Ticket(LocalQuestTicketKind.AnyQuest,71),discount);
        Check.Equal((ushort)108,effects.Character.Gameplay.Progression.Sp);Check.Equal((ushort)25,effects.Character.Gameplay.Progression.Tp);
        Check.Equal((byte)1,effects.Character.Gameplay.Quests.Cleared[72]);Check.True(effects.Completed.SequenceEqual(new ushort[]{71,72}));
        Check.Equal((byte)1,effects.Character.Gameplay.Progression.GrowType);
        return Task.CompletedTask;
    }

    private static Task Unsupported()
    {
        var good=Quest(80);var unsupported=Quest(81) with {UnsupportedReason="Unsupported account owner"};
        var result=Complete(Character(),Ticket(LocalQuestTicketKind.Quest),good,unsupported);
        Check.True(result.Completed.SequenceEqual(new ushort[]{80}));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.AnyQuest,80,81),good,unsupported));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.AnyQuest,80),good with {ProhibitedFlags=["disable quest clear"]}));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.Assist),good));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.All) with {TemplateId=490017395},good with {Grade="epic"}));
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.All) with {TemplateId=10319239},good with {Grade="epic"}));
        result=Complete(Character(),Ticket(LocalQuestTicketKind.Side),good with {Grade="achievement"},Quest(82,20,"achievement") with {Name="[盾牌]使命"});
        Check.True(result.Completed.SequenceEqual(new ushort[]{80}));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Check.Throws<OperationCanceledException>(()=>LocalQuestTicketRules.Complete(Character(),Ticket(LocalQuestTicketKind.Quest),[good],Skills,cancellation.Token));
        return Task.CompletedTask;
    }

    // The verified 110CN all-quest ticket carries no target list; its scope is
    // the whole ordinary mainline. A later chapter must clear even though its
    // prerequisite is still pending, because the same ticket clears that too.
    private static Task AllTicketsSweepOwnPrerequisites()
    {
        var first=Quest(700,20,"epic");
        var second=Quest(701,30,"epic") with {Required=[[700]]};
        var third=Quest(702,40,"epic") with {Required=[[701]]};
        var ticket=Ticket(LocalQuestTicketKind.All) with {TemplateId=10319239,MinimumLevel=1,VerifiedPerfectAll110=true};
        var result=Complete(Character(),ticket,first,second,third);
        Check.True(result.Completed.SequenceEqual(new ushort[]{700,701,702}));
        // An ordinary ticket kind still refuses a pending external prerequisite.
        var side=Quest(703,30,"side") with {Required=[[700]]};
        Check.Throws<InvalidDataException>(()=>Complete(Character(),Ticket(LocalQuestTicketKind.Quest),side));
        return Task.CompletedTask;
    }

    private sealed class DiscountAwakeningSkillCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition Active2 {get;}=new(245,true,85,5,[10],[0,10,0,0,0,0],[1],[2],
            [0,0,0, 0,10,10, 0,0,0, 0,0,0, 0,0,0, 0,0,0],[200],[],0,"SYNTHETIC")
            {QuestDiscount=new(6413,[200])};
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id==245?Active2:null;
        public ImmutableArray<LocalSkillDefinition> AutomaticAwakeningSkills(byte job)=>job==0?[Active2]:[];
    }

    private static Task AllQuestTicketsDeferAwakeningAwardsAndIncludeRealization()
    {
        var skillCatalog=new DiscountAwakeningSkillCatalog();
        // 非 10319239 的 110 级完美任务完成券（如组合包 490031532、升级礼盒 490033795），VerifiedPerfectAll110=false。
        var ticket=Ticket(LocalQuestTicketKind.All) with {TemplateId=490031532,MinimumLevel=110,VerifiedPerfectAll110=false};
        LocalQuestTicketQuestDefinition[] chain=[
            Quest(974,50,"achievement") with {Job=0,Grow=1,AdvancementChain=2},
            Quest(977,50,"achievement") with {Job=0,Grow=1,AdvancementChain=2,AwakeningAward=new(0,1,1),Required=[[974]]},
            // 二觉终点 4929 的 ID 小于前序 5143..5146（110CN PVF 53 个职业的真实结构）
            Quest(4926,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3},
            Quest(4929,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3,AwakeningAward=new(0,1,2),Required=[[5146]]},
            Quest(5143,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3,Required=[[4926]]},
            Quest(5144,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3,Required=[[5143]]},
            Quest(5145,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3,Required=[[5144]]},
            Quest(5146,75,"achievement") with {Job=0,Grow=1,AdvancementChain=3,Required=[[5145]]},
            // 三觉终点 6423 的 ID 小于二觉阶段卷轴任务 12313（级联清除 6413 并解锁 245 免费自动学习）
            Quest(12301,97,"epic"),
            Quest(6420,100,"achievement") with {AdvancementChain=4,Required=[[6413],[12313]]},
            Quest(6421,100,"achievement") with {AdvancementChain=4,Required=[[6420]]},
            Quest(6422,100,"achievement") with {AdvancementChain=4,Required=[[6421]]},
            Quest(6423,100,"achievement") with {AdvancementChain=4,AwakeningAward=new(-1,-1,3),Required=[[6422]]},
            Quest(12313,100,"achievement") with {AdvancementChain=4,Required=[[12301]],CascadeClear=[6413],
                Targets=[new(-1,-1,2)],SkillEffects=[new(0,245,true,false)]}
        ];
        var res=LocalQuestTicketRules.Complete(Character(110,1),ticket,chain.ToImmutableArray(),skillCatalog);
        var p=res.Character.Gameplay;
        Check.Equal((byte)0x31,p.Progression.GrowType);
        foreach(ushort qid in new ushort[]{974,977,4926,5143,5144,5145,5146,4929,12301,12313,6413,6420,6421,6422,6423})
            Check.Equal((byte)1,p.Quests.Cleared.GetValueOrDefault(qid));
        Check.Equal((byte)6,p.Skills.Single(s=>s.Id==245).Level);

        // 外传职业（黑暗武士 Job=9）二觉自觉 grade="realization" 且 5138 < 6867..6870
        var dk=Character(110,0) with {Job=9};
        LocalQuestTicketQuestDefinition[] dkChain=[
            Quest(3423,50,"epic") with {Job=9,AdvancementChain=2,AwakeningAward=new(9,0,1)},
            Quest(5135,75,"realization") with {Job=9,AdvancementChain=3},
            Quest(5138,75,"realization") with {Job=9,AdvancementChain=3,AwakeningAward=new(9,0,2),Required=[[6870]]},
            Quest(6867,75,"realization") with {Job=9,AdvancementChain=3,Required=[[5135]]},
            Quest(6870,75,"realization") with {Job=9,AdvancementChain=3,Required=[[6867]]},
            Quest(12301,97,"epic"),
            Quest(6420,100,"achievement") with {AdvancementChain=4,Required=[[6413],[12313]]},
            Quest(6423,100,"achievement") with {AdvancementChain=4,AwakeningAward=new(-1,-1,3),Required=[[6420]]},
            Quest(12313,100,"achievement") with {AdvancementChain=4,Required=[[12301]],CascadeClear=[6413],Targets=[new(-1,-1,2)]}
        ];
        var dkRes=LocalQuestTicketRules.Complete(dk,ticket,dkChain.ToImmutableArray(),skillCatalog);
        Check.Equal((byte)0x30,dkRes.Character.Gameplay.Progression.GrowType);
        foreach(ushort qid in new ushort[]{3423,5135,6867,6870,5138,12301,12313,6413,6420,6423})
            Check.Equal((byte)1,dkRes.Character.Gameplay.Quests.Cleared.GetValueOrDefault(qid));
        return Task.CompletedTask;
    }

    private static Task LegacyAllQuestTicketAutoRecoveryWithout10319239Cooldown()
    {
        var skillCatalog=new DiscountAwakeningSkillCatalog();
        var brokenCleared=ImmutableDictionary<ushort,byte>.Empty
            .Add(12301,1).Add(6420,1).Add(6421,1).Add(6422,1).Add(6423,1);
        var broken=Character(110,0x31) with
        {
            Gameplay=new([new(245,1,0)],new(0,100,25,0x31,156,156,0,100,100),
                new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,brokenCleared),true)
            {
                QuestTicketCooldowns=ImmutableDictionary<uint,long>.Empty.Add(490031532,123456)
            }
        };
        var account=LocalAccountSnapshot.Empty(Guid.NewGuid()) with {Epoch=1,Selected=broken,Characters=[broken],Phase=LocalEntryPhase.TownReady};
        var now=new DateTimeOffset(2026,12,27,1,0,0,TimeSpan.Zero);
        var repaired=LocalAutomaticAwakeningRules.Recover(account,skillCatalog,now);
        Check.Equal((byte)1,repaired.Quests.Cleared.GetValueOrDefault((ushort)12313));
        Check.Equal((byte)1,repaired.Quests.Cleared.GetValueOrDefault((ushort)6413));
        Check.Equal((ushort)300,repaired.Progression.Sp);
        Check.Equal((byte)6,repaired.Skills.Single(s=>s.Id==245).Level);
        var again=LocalAutomaticAwakeningRules.Recover(account with {Selected=broken with {Gameplay=repaired}},skillCatalog,now);
        Check.Equal((ushort)300,again.Progression.Sp);
        Check.Equal((byte)6,again.Skills.Single(s=>s.Id==245).Level);
        return Task.CompletedTask;
    }

    private sealed class SkillCatalog : ILocalSkillCatalog    {
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 50 or 101 or 102 or 103
            ?new(id,false,1,0,[10],[],[],[],[],[10],[],0,"SYNTHETIC")
                {QuestDiscount=id==50?new(71,[4]):null}:null;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>
            Enumerable.Range(1,growType>>4).Select(stage=>new LocalSkillRequirement((ushort)(100+stage),1)).ToImmutableArray();
    }
}
