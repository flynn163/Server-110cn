using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAutomaticAwakeningRecovery(DateTimeOffset CheckedAt)
{
    public byte? SwitchCurrent {get;init;}
}
public sealed record LocalAutomaticAwakeningRecoverCommand(bool PreserveCommerceReplay=false) : SessionCommand;

public static class LocalAutomaticAwakeningRules
{
    // Native reason12 also covers second-awakening skills whose quest discount
    // makes their SP cost zero. These ranks must be supplied by the server;
    // the skill window deliberately refuses manual changes in that state.
    public static byte FreeLevel(LocalSkillDefinition skill,byte level,LocalGameplayProfile profile,bool skillMaster=false)
    {
        // Fixed first-awakening actives grow with character level in the 110
        // resource. They are neither purchasable nor contract-bonus ranks.
        // The explicit marker and branch/stage cap prevent granting ordinary
        // zero-cost skills or another profession's awakening.
        if(profile.Initialized&&profile.Progression.GrowType>>4>=1&&skill.Active&&skill.FixedLevel
            &&!skill.OrdinarySp&&!skill.UsesTp&&!skill.ExpertSkill&&!skill.GuildSkill
            &&skill.SecondFitness.Contains(1)&&skill.SecondFitness.All(n=>n==1)&&skill.Available(profile))
        {
            int fixedCap=skill.Cap(level,profile.Progression.GrowType);
            for(int rank=1;rank<=fixedCap;rank++)if(skill.Cost(rank,profile.Quests)!=0)return 0;
            return checked((byte)fixedCap);
        }
        if(!profile.Initialized||profile.Progression.GrowType>>4<2||!skill.OrdinarySp
            ||!skill.SecondFitness.Contains(2)||skill.QuestDiscount is not {} discount
            ||!discount.Amounts.Any(n=>n>0)||profile.Quests.Cleared.GetValueOrDefault(discount.QuestId)==0
            ||!skill.Available(profile))return 0;
        int cap=skill.Cap(level,profile.Progression.GrowType,skillMaster);
        for(int rank=1;rank<=cap;rank++)if(skill.Cost(rank,profile.Quests)!=0)return 0;
        return checked((byte)cap);
    }
    public static LocalGameplayProfile RestorePage(byte job,byte level,LocalGameplayProfile profile,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        if(!profile.Initialized)return profile;
        List<LocalLearnedSkill>? rows=null;HashSet<ushort>? used=null;
        foreach(var definition in catalog.AutomaticAwakeningSkills(job))
        {
            LocalSkillsRules.ValidateDefinition(definition);
            byte rank=FreeLevel(definition,level,profile,skillMaster);
            var previous=profile.Skills.SingleOrDefault(s=>s.Id==definition.Id);
            if(previous is not null&&ForeignFreeRank(definition,profile,previous.Level))
            {
                rows??=profile.Skills.ToList();rows.RemoveAll(s=>s.Id==definition.Id);
                used?.Remove(previous.Slot);continue;
            }
            if(rank==0)continue;
            if(previous is not null&&previous.Level>=rank)continue;
            rows??=profile.Skills.ToList();used??=rows.Select(s=>s.Slot).ToHashSet();
            if(previous is not null)rows[rows.FindIndex(s=>s.Id==definition.Id)]=previous with {Level=rank};
            else
            {
                ushort slot=LocalSkillsRules.Allocate(used,definition.Active,job);used.Add(slot);rows.Add(new(definition.Id,rank,slot));
            }
        }
        if(rows is null)return profile;
        var learned=rows.OrderBy(s=>s.Id).ToImmutableArray();LocalSkillsRules.Validate(learned);
        return profile with {Skills=learned};
    }
    private static bool ForeignFreeRank(LocalSkillDefinition skill,LocalGameplayProfile profile,byte rank)
    {
        int branch=profile.Progression.GrowType&15;
        if(profile.Progression.GrowType>>4<2||branch>5||skill.FreeLevel>0||!skill.OrdinarySp
            ||!skill.SecondFitness.Contains(2)||skill.SecondMaximum.IsEmpty||skill.QuestDiscount is not {} discount
            ||!discount.Amounts.Any(n=>n>0)||profile.Quests.Cleared.GetValueOrDefault(discount.QuestId)==0)return false;
        int primary=skill.GrowMaximum.Length==1?skill.GrowMaximum[0]:branch<skill.GrowMaximum.Length?skill.GrowMaximum[branch]:0;
        if(primary>0||Enumerable.Range(0,3).Any(stage=>skill.SecondMaximum[branch*3+stage]>0))return false;
        // Remove only an explicitly foreign, fully discounted awakening. Do
        // not refund zero-cost ranks or prune ordinary/paid/temporary skills.
        for(int level=1;level<=rank;level++)if(skill.Cost(level,profile.Quests)!=0)return false;
        return true;
    }
    public static LocalGameplayProfile Recover(LocalAccountSnapshot account,ILocalSkillCatalog catalog,DateTimeOffset now)
    {
        var character=account.Selected??throw new InvalidDataException("Automatic awakening recovery requires a selected character");
        var original=character.Gameplay;
        if(!original.Initialized)return original;
        // Reuse the existing exact expiry/refund rule before computing the
        // automatic cap. The inactive ordinary page shares the contract;
        // an existing duel page does not receive its +5 learning allowance.
        var profile=LocalSkillMasterRules.Expire(account,original,catalog,now);
        bool master=LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0;
        // 旧版任意全任务券（含 10319239、490031532、490033795 等）可能先完成三觉 6423，漏掉卷轴 12313 及其级联折扣 6413。
        // 正常流程中 6420 严格前置 6413 或 12313，故仅修复已三觉且 12301 与 6420~6423 全清但 12313/6413 均缺失的存档。
        var quests=profile.Quests;
        if(character.Level>=100&&profile.Progression.GrowType>>4==3
            &&quests.Cleared.GetValueOrDefault((ushort)6413)==0
            &&quests.Cleared.GetValueOrDefault((ushort)12313)==0
            &&!quests.Active.ContainsKey(6413)&&!quests.Active.ContainsKey(12313)
            &&new ushort[]{12301,6420,6421,6422,6423}.All(id=>quests.Cleared.GetValueOrDefault(id)>0))
        {
            // 按本职业技能资源退还实际支付的折扣差额，不重发卷轴或其他实物奖励。
            var effects=profile.Skills.Concat(profile.SkillStyles?.Other.Skills??[])
                .Concat(profile.DuelSkills?.Skills??[]).Select(s=>s.Id).Distinct()
                .Where(id=>catalog.Get(character.Job,id) is {OrdinarySp:true,QuestDiscount.QuestId:6413})
                .Select(id=>new LocalSkillQuestEffect(character.Job,id,true,false)).ToImmutableArray();
            var repaired=profile with {Quests=quests with {Cleared=quests.Cleared.SetItem(12313,1).SetItem(6413,1)}};
            profile=LocalSkillsRules.ApplyQuestEffects(character.Job,character.Level,profile,repaired,effects,catalog,master);
        }
        var current=RestorePage(character.Job,character.Level,profile,catalog,master);
        if(profile.SkillStyles is {} styles)
        {
            var other=LocalSkillStyles.Other(profile);var restored=RestorePage(character.Job,character.Level,other,catalog,master);
            if(!ReferenceEquals(other,restored))current=current with {SkillStyles=styles with {Other=LocalSkillStyles.CapturePage(restored)}};
        }
        if(profile.DuelSkills is not null)
        {
            var duel=LocalSkillBuilds.ForDuel(profile);var restored=RestorePage(character.Job,character.Level,duel,catalog);
            if(!ReferenceEquals(duel,restored))current=current with {DuelSkills=LocalSkillBuilds.Capture(restored)};
        }
        return current;
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalCharacter next,LocalAutomaticAwakeningRecovery recovery,ILocalSkillCatalog catalog)
    {
        if(recovery.CheckedAt.ToUnixTimeSeconds()<=0||account.Selected is not {Gameplay.Initialized:true} original)
            throw new InvalidDataException("Automatic awakening recovery requires an initialized owner and clock");
        var profile=Recover(account,catalog,recovery.CheckedAt);
        if(recovery.SwitchCurrent is {} current)profile=LocalSkillStyles.Switch(profile,current);
        var expected=original with {Gameplay=profile};
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected},account with {Selected=next}))
            throw new InvalidDataException("Automatic awakening recovery must preserve unrelated facts and exact skill balances");
    }
}
