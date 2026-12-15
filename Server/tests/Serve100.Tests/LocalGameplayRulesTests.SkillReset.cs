using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal static IEnumerable<(string,Func<Task>)> SkillResetCases()
    {
        yield return("Gameplay duel builds migrate once and keep independent SP TP through reset growth replacement",DuelBuildBalances);
        yield return("Gameplay duel builds apply shared advancement and quest refunds to their own ranks",DuelBuildSharedGrants);
        yield return("Gameplay skill reset refunds paid ranks preserves initial advancement special slots TP and repeats",SkillReset);
        yield return("Gameplay skill reset unknown provenance dependencies overflow and invalid trees reject atomically",SkillResetRefusals);
    }
    private sealed class ResetSkillsCatalog(bool dependentSpecial=false,int discount=5) : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)
        {
            if(job!=0 || id is not (10 or 20 or 30 or 40 or 41 or 50))return null;
            var definition=new LocalSkillDefinition(id,id<40,1,0,[10],[],[],[],[],
                id==10?[10,20,30,40]:id==30?[30,40]:[50],
                id==50 && dependentSpecial?[new(30,1)]:[],id is 10 or 40?(byte)1:(byte)0,"RESET-SYNTHETIC",id!=50);
            return id==30?definition with {QuestDiscount=new(400,[discount,discount*2])}:definition;
        }
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,2,0),new(40,1,102),new(41,1,103)];
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>[new(20,3)];
    }
    private static LocalGameplayProfile ResetProfile()=>new(
        [new(10,4,9),new(20,4,14),new(30,2,1),new(40,1,102),new(50,2,103)],
        new(123456,7,17,0x31,91,156,20261015,432,321),
        LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(400,1)},true);
    private static Task SkillReset()
    {
        var profile=ResetProfile();var catalog=new ResetSkillsCatalog();
        foreach(byte tree in new byte[]{0,1})
        {
            var plan=LocalSkillResetRules.Reset(0,100,profile,tree,catalog);
            // Saved7 + ranks3/4(30+40) + rank4(50) + discounted ranks1/2(25+30).
            Check.Equal((ushort)182,plan.Sp);Check.Equal((ushort)17,plan.Tp);Check.Equal(tree,plan.Tree);Check.Equal((byte)0,plan.Mode);
            Check.True(plan.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,9),new(20,3,14),new(40,1,102),new(50,2,103)}));
            Check.True(plan.Changed.SequenceEqual(new LocalLearnedSkill[]{new(10,2,9),new(20,3,14),new(30,0,1)}));
            Check.Equal((ushort)7,profile.Progression.Sp);Check.Equal(5,profile.Skills.Length);
            var after=profile with {Skills=plan.Skills,Progression=profile.Progression with {Sp=plan.Sp,Tp=plan.Tp}};
            var repeat=LocalSkillResetRules.Reset(0,100,after,tree,catalog);
            Check.True(repeat.Skills==after.Skills);Check.True(repeat.Changed.IsEmpty);Check.Equal(plan.Sp,repeat.Sp);Check.Equal(plan.Tp,repeat.Tp);
            Check.Equal(profile.Progression with {Sp=plan.Sp},after.Progression);Check.Equal(profile.Quests,after.Quests);
        }
        var undiscounted=LocalSkillResetRules.Reset(0,100,profile with {Quests=LocalQuestState.Empty},0,catalog);
        Check.Equal((ushort)197,undiscounted.Sp);
        var freeDiscount=LocalSkillResetRules.Reset(0,100,profile,0,new ResetSkillsCatalog(discount:100));
        Check.Equal((ushort)127,freeDiscount.Sp);Check.True(freeDiscount.Skills.All(s=>s.Id!=30));
        var empty=profile with {Skills=[]};var unchanged=LocalSkillResetRules.Reset(0,100,empty,0,catalog);
        Check.True(unchanged.Skills==empty.Skills);Check.Equal((ushort)7,unchanged.Sp);Check.Equal((ushort)17,unchanged.Tp);
        return Task.CompletedTask;
    }
    private static Task SkillResetRefusals()
    {
        var profile=ResetProfile();var catalog=new ResetSkillsCatalog();
        foreach(byte tree in new byte[]{2,254,255})SkillError(7,()=>LocalSkillResetRules.Reset(0,100,profile,tree,catalog));
        foreach(var invalid in new[]{profile with {Initialized=false},profile with {Progression=profile.Progression with {GrowType=0x36}}})
            SkillError(7,()=>LocalSkillResetRules.Reset(0,100,invalid,0,catalog));
        SkillError(7,()=>LocalSkillResetRules.Reset(0,0,profile,0,catalog));
        Check.Equal((ushort)7,LocalSkillResetRules.Reset(16,100,profile with {Skills=[]},0,catalog).Sp);
        SkillError(7,()=>LocalSkillResetRules.Reset(17,100,profile,0,catalog));
        SkillError(18,()=>LocalSkillResetRules.Reset(0,100,profile with {Progression=profile.Progression with {Sp=ushort.MaxValue}},0,catalog));
        // Retaining a special skill that requires a refunded rank rejects the
        // complete operation, instead of deleting the special skill or its prerequisite.
        SkillError(19,()=>LocalSkillResetRules.Reset(0,100,profile,0,new ResetSkillsCatalog(dependentSpecial:true)));
        var unknown=profile with {Skills=profile.Skills.Add(new(999,4,104))};
        SkillError(7,()=>LocalSkillResetRules.Reset(0,100,unknown,0,catalog));
        Check.True(unknown.Skills.Single(s=>s.Id==999)==new LocalLearnedSkill(999,4,104));Check.Equal((ushort)7,unknown.Progression.Sp);
        // With no refundable ordinary ranks, preserve even unknown rows exactly;
        // do not call Train with an empty batch or synthesize a definition/refund.
        var onlyProtected=profile with {Skills=[new(10,1,9),new(20,2,14),new(40,1,102),new(50,2,103),new(999,4,104)]};
        var noChange=LocalSkillResetRules.Reset(0,100,onlyProtected,0,catalog);
        Check.True(noChange.Skills==onlyProtected.Skills);Check.True(noChange.Changed.IsEmpty);
        Check.Equal((ushort)7,noChange.Sp);Check.Equal((ushort)17,noChange.Tp);
        return Task.CompletedTask;
    }
}
