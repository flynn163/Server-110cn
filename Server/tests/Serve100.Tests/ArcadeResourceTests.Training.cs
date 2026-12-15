using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ArcadeResourceTests
{
    private const string TrainingRules="""
        [Arcade ApcInfo]
        [growType]
        1
        [Arcade index]
        80
        [APC Index]
        1 1001 1 1002
        [/APC Index]
        [Random APC Index]
        2001 2002 2003 2004 2005 2006 2007
        [/Random APC Index]
        [Arcade index]
        81
        [APC Index]
        [/APC Index]
        [Arcade index]
        82
        [APC Index]
        1 1003
        [/APC Index]
        [/Arcade ApcInfo]
        """;
    private static IEnumerable<(string,Func<Task>)> TrainingCases()
    {
        yield return("Arcade training catalog freezes quest2672 through2674 native indices fixed rounds and random pools",TrainingModes);
        yield return("Arcade training catalog keeps optional missing modes closed and rejects malformed or missing resources",TrainingMalformed);
    }
    private static string TrainingInfo()=>Mode(0,5,99)+Mode(1,6,6)+Mode(2,7,3)
        +TrainingMode(80,0,2)+TrainingMode(81,0,2)+TrainingMode(82,1,4);
    private static string TrainingMode(int index,int difficulty,int rounds)=>$"[Arcade Info]\n[index]\n{index}\n[difficulty]\n{difficulty}\n[max round]\n{rounds}\n[max UsebleCoin]\n99\n[Random APC Index]\n{DefaultPool}\n[/Random APC Index]\n[/Arcade Info]\n";
    private static LocalArcadeCatalog TrainingCatalog(string rules=TrainingRules,string? info=null)
        =>Catalog(rules,info??TrainingInfo());
    private static Task TrainingModes()
    {
        var texts=Texts(TrainingRules,TrainingInfo());var catalog=new LocalArcadeCatalog(texts,Aics());
        Check.Throws<InvalidOperationException>(()=>catalog.GetTraining(Character(),2672));
        Check.Equal(306,catalog.Prepare());
        var first=catalog.GetTraining(Character(),2672)!;
        Check.Equal((byte)80,first.Index);Check.Equal((byte)0,first.Difficulty);Check.Equal(2,first.Rounds);Check.Equal(99,first.MaximumRevives);
        Check.Equal(1001u,first.FixedOpponents[1]);Check.Equal(1,first.FixedOpponents.Count);
        Check.True(first.RandomOpponents!.SetEquals(Enumerable.Range(2001,7).Select(i=>(uint)i)));
        Check.True(first.Opponents.SetEquals(first.RandomOpponents!.Append(1001u))&&!first.Opponents.Contains(1002));
        var second=catalog.GetTraining(Character(),2673)!;
        Check.Equal((byte)81,second.Index);Check.Equal((byte)0,second.Difficulty);Check.Equal(2,second.Rounds);
        Check.True(second.FixedOpponents.IsEmpty&&second.RandomOpponents!.SetEquals(Enumerable.Range(100,7).Select(i=>(uint)i)));
        var final=catalog.GetTraining(Character(),2674)!;
        Check.Equal((byte)82,final.Index);Check.Equal((byte)1,final.Difficulty);Check.Equal(4,final.Rounds);Check.Equal(1003u,final.FixedOpponents[1]);
        Check.Equal(first,catalog.GetTraining(Character(grow:0x21),2672));
        Check.True(catalog.Get(Character(),80) is null&&catalog.GetTraining(Character(),2676) is null);
        Check.True(catalog.GetTraining(Character(job:16),2672) is not null);
        foreach(var invalid in new[]{Character(job:17),Character(grow:6),Character(grow:0x41)})Check.True(catalog.GetTraining(invalid,2672) is null);
        var fallback=catalog.GetTraining(Character(job:9),2672)!;
        Check.True(fallback.FixedOpponents.IsEmpty&&fallback.RandomOpponents!.SetEquals(Enumerable.Range(100,7).Select(i=>(uint)i)));
        texts[Root+"arcadeinfo.etc"]="invalid after freeze";texts[Root+"arcadeapclist/sword.etc"]="invalid after freeze";
        Check.Equal(first,catalog.GetTraining(Character(),2672));Check.Equal(306,catalog.Prepare());
        return Task.CompletedTask;
    }
    private static Task TrainingMalformed()
    {
        var ordinary=Catalog();ordinary.Prepare();Check.True(ordinary.GetTraining(Character(),2672) is null);
        foreach(string rules in new[]{TrainingRules.Replace("1 1001 1 1002","3 1001",StringComparison.Ordinal),
            TrainingRules.Replace("1 1001 1 1002","1 1001 2",StringComparison.Ordinal),
            TrainingRules.Replace("1 1003","1 999999",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>TrainingCatalog(rules).Prepare());
        Check.Throws<InvalidDataException>(()=>TrainingCatalog(info:TrainingInfo()+Mode(80,2,99)).Prepare());
        return Task.CompletedTask;
    }
    private static void VerifyActualTraining(LocalArcadeCatalog catalog)
    {
        foreach(byte job in Enumerable.Range(0,17).Select(i=>(byte)i))
        foreach(byte grow in Enumerable.Range(0,6).Select(i=>(byte)i))
        foreach(var (quest,index,difficulty,rounds) in new(ushort,byte,byte,int)[]{(2672,80,0,2),(2673,81,0,2),(2674,82,1,4)})
        {
            var definition=catalog.GetTraining(Character(job,grow),quest)!;
            Check.Equal(index,definition.Index);Check.Equal(difficulty,definition.Difficulty);Check.Equal(rounds,definition.Rounds);Check.Equal(99,definition.MaximumRevives);
            Check.True(definition.RandomOpponents is not null&&definition.RandomOpponents.IsSubsetOf(definition.Opponents));
            Check.True(definition.FixedOpponents.All(pair=>pair.Key>=1&&pair.Key<=rounds&&definition.Opponents.Contains(pair.Value)));
        }
        var first=catalog.GetTraining(Character(),2672)!;
        Check.Equal(1201u,first.FixedOpponents[1]);Check.True(first.RandomOpponents!.SetEquals(new uint[]{1202,1203,1204}));
        Check.True(catalog.GetTraining(Character(),2673)!.FixedOpponents.IsEmpty);
        Check.Equal(1205u,catalog.GetTraining(Character(),2674)!.FixedOpponents[1]);
    }
    private static void VerifyActualTrainingQuests(PvfResourceProvider resources)
    {
        var catalog=new LocalQuestCatalog(resources);Check.Equal(3,catalog.Prepare([2672,2673,2674]));
        var experience=LocalQuestExperienceTable.Parse(resources.ReadText("n_quest/questparameter.etc",1024*1024));
        var index=resources.ReadIndex("quest",1024*1024);
        foreach(ushort id in new ushort[]{2672,2673,2674})
        {
            var quest=catalog.Get(id)!;
            Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"Actual training quest is unsupported");Check.True(LocalQuestDuelTraining.Supported(quest));
            Check.Equal(LocalQuestKind.DuelTraining,quest.Kind);Check.Equal(3,quest.Data.Take(3).Count());
            Check.Equal((byte)50,quest.MinimumLevel);Check.True(quest.MaximumLevel>=100);
            Check.True(quest.Data.SequenceEqual(id==2672?new[]{1,1,1,0}:id==2673?new[]{1,0,0,2}:new[]{1,1,1,1}));
            string text=resources.ReadText(index.Entries[id],1024*1024);var policy=LocalQuestCatalog.ExperiencePolicy(text);
            Check.True(policy.IgnoreLevel&&!policy.NoExperience);
            foreach(byte level in new byte[]{50,100})
            {
                uint expected=experience.Calculate(policy,level);Check.True(expected>0);
                Check.Equal(expected,catalog.ExperienceReward(quest,level));
            }
            Check.Equal(id==2674?(ushort)2:(ushort)0,quest.TpAward);
            Check.True(quest.Materials.SequenceEqual(id==2674?new LocalQuestItemRequirement[]{new(LocalQuestDuelTraining.Manual,1)}:[]));
        }
        VerifyActualTrainingSkills(resources);
    }
    private static void VerifyActualTrainingSkills(PvfResourceProvider resources)
    {
        var skills=new LocalSkillCatalog(resources);Check.True(skills.Prepare([0])>0);Check.True(skills.SupportsBranch(0,1));
        string text=resources.ReadText("skill/autoskill/swordmanautoskill.skl",1024*1024);
        var branch=Regex.Match(text,@"(?is)\[character type\]\s*0\s+1\s+(.*?)(?=\[character type\]|\z)");Check.True(branch.Success);
        var pvp=Regex.Match(branch.Groups[1].Value,@"(?is)\[pvp\](.*?)\[/pvp\]");Check.True(pvp.Success);
        var auto=Regex.Match(pvp.Groups[1].Value,@"(?is)\[auto skill list\](.*?)\[/auto skill list\]");Check.True(auto.Success);
        int[] data=Regex.Matches(auto.Groups[1].Value,@"-?\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
        Check.True(data.Length>0&&data.Length%4==0);
        var character=Character();character=character with {Gameplay=character.Gameplay with {Initialized=true}};
        foreach(ushort id in new ushort[]{2672,2674})
        {
            byte boundary=LocalDuelTrainingSkillRules.Level(id);var profile=LocalDuelTrainingSkillRules.Reset(character,id,skills);
            Check.Equal((ushort)10770,profile.Progression.Sp);Check.Equal((ushort)0,profile.Progression.Tp);
            Check.True(profile.Skills.All(row=>skills.Get(0,row.Id) is {UsesTp:false} definition&&definition.RequiredLevel<boundary));
            bool covered=false;
            // Select one actual PVP scheme row whose higher native character-level
            // rank is legal now but would fail if35/50 were used as the rank cap.
            foreach(var row in data.Chunk(4))
            {
                if(row[0] is <=0 or >ushort.MaxValue||row[1]<=0)continue;ushort skillId=(ushort)row[0];var definition=skills.Get(0,skillId);
                if(definition is null||definition.UsesTp||!definition.Purchasable||definition.RequiredLevel>=boundary||!definition.Available(profile))continue;
                if(definition.Prerequisites.Any(required=>!profile.Skills.Any(learned=>learned.Id==required.Id&&learned.Level>=required.Level)))continue;
                int current=profile.Skills.SingleOrDefault(learned=>learned.Id==skillId)?.Level??0;
                int target=Math.Min(row[1],definition.Cap(character.Level,1));
                if(target<=current||target<=definition.Cap(boundary,1))continue;
                long cost=Enumerable.Range(current+1,target-current).Sum(rank=>(long)definition.Cost(rank,profile.Quests));
                if(cost>profile.Progression.Sp)continue;
                var plan=LocalDuelTrainingSkillRules.Train(0,character.Level,id,profile,0,new(0,3,[new(skillId,checked((byte)(target-current)),false)]),skills);
                Check.Equal((byte)target,plan.Skills.Single(learned=>learned.Id==skillId).Level);Check.Equal((ushort)0,plan.Tp);covered=true;break;
            }
            Check.True(covered,"Actual SwordMan PVP scheme has no legal higher-rank training representative for quest"+id);
        }
    }
}
