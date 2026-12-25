using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Replaces a branch at the same awakening stage using saved paid ranks.</summary>
public static class LocalClassReplacementSkills
{
    /// <summary>GM 强制转职（可跨基础职业或跨觉醒阶段）：按目标职业/阶段重建免费技能，旧职业技能已购买等级折算为 SP/TP 返还。</summary>
    public static LocalGameplayProfile SwitchJob(byte oldJob,byte newJob,byte level,LocalGameplayProfile profile,byte targetGrow,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        byte oldGrow=profile.Progression.GrowType;
        if(!profile.Initialized || oldJob>catalog.MaxJob || newJob>catalog.MaxJob || level==0
            || oldGrow>0x35 || targetGrow>0x35 || (targetGrow&15) is <1 or >5 || (targetGrow>>4)>3
            || !catalog.SupportsBranch(newJob,(byte)(targetGrow&15)))
            throw new LocalSkillRuleException("Unsupported class change",7);
        LocalSkillsRules.Validate(profile.Skills);
        var oldInitial=catalog.Initial(oldJob);LocalSkillsRules.Validate(oldInitial);
        var newInitial=catalog.Initial(newJob);LocalSkillsRules.Validate(newInitial);
        var oldInitialLevels=oldInitial.ToDictionary(s=>s.Id,s=>s.Level);
        var oldGrants=catalog.AdvancementGrants(oldJob,level,oldGrow).ToDictionary(s=>s.Id,s=>s.Level);
        var rows=new List<LocalLearnedSkill>();
        long sp=profile.Progression.Sp,tp=profile.Progression.Tp;
        foreach(var saved in profile.Skills)
        {
            var definition=catalog.Get(oldJob,saved.Id)
                ??throw new LocalSkillRuleException("Class change skill is absent from character job",7);
            if(definition.ExpertSkill)
            {
                if(oldJob==newJob)rows.Add(saved);
                continue;
            }
            int commonFree=Math.Max(definition.FreeLevel,oldInitialLevels.GetValueOrDefault(saved.Id));
            int oldFree=Math.Max(commonFree,oldGrants.GetValueOrDefault(saved.Id));
            if(!definition.Purchasable && saved.Level>oldFree)
                throw new LocalSkillRuleException("Class change cannot account for special paid skill ranks",7);
            for(int rank=oldFree+1;rank<=saved.Level;rank++)
                if(definition.UsesTp)tp=checked(tp+definition.TpCost(rank));
                else sp=checked(sp+definition.Cost(rank,profile.Quests));
            if(oldJob==newJob)
            {
                int retained=Math.Min(saved.Level,commonFree);
                if(retained>0)rows.Add(saved with {Level=checked((byte)retained)});
            }
        }
        if(tp>ushort.MaxValue)throw new LocalSkillRuleException("Class change refund exceeds TP wire capacity",18);
        if(sp>ushort.MaxValue)throw new LocalSkillRuleException("Class change refund exceeds SP wire capacity",18);
        var used=rows.Select(s=>s.Slot).ToHashSet();
        foreach(var grant in newInitial.Select(s=>new LocalSkillRequirement(s.Id,s.Level))
            .Concat(catalog.AdvancementGrants(newJob,level,targetGrow)))
        {
            if(grant.Id==0||grant.Level==0)throw new InvalidDataException("Invalid class change skill grant");
            var definition=catalog.Get(newJob,grant.Id)
                ??throw new LocalSkillRuleException("Class change skill is absent from target job",7);
            int index=rows.FindIndex(s=>s.Id==grant.Id);
            if(index>=0)
            {
                if(rows[index].Level<grant.Level)rows[index]=rows[index] with {Level=grant.Level};
            }
            else
            {
                ushort slot=Allocate(used,definition.Active,newJob);used.Add(slot);
                rows.Add(new(grant.Id,grant.Level,slot));
            }
        }
        var skills=rows.OrderBy(s=>s.Id).ToImmutableArray();LocalSkillsRules.Validate(skills);
        var next=profile with {Skills=skills,
            Progression=profile.Progression with {GrowType=targetGrow,Sp=(ushort)sp,Tp=(ushort)tp},
            DuelSkills=null,SkillStyles=null};
        return LocalAutomaticAwakeningRules.RestorePage(newJob,level,next,catalog,skillMaster);

        static ushort Allocate(HashSet<ushort> used,bool active,byte job)
        {
            if(active)for(ushort slot=0;slot<12;slot++)if(!used.Contains(slot))return slot;
            for(ushort slot=102;slot<=254;slot++)if(!used.Contains(slot))return slot;
            throw new LocalSkillRuleException("No learned skill slot is available",7);
        }
    }
    public static LocalGameplayProfile Replace(byte job,byte level,LocalGameplayProfile profile,byte targetGrow,ILocalSkillCatalog catalog,bool skillMaster=false)
    {
        byte oldGrow=profile.Progression.GrowType;
        if(!profile.Initialized || job>16 || level==0 || oldGrow>0x35 || targetGrow>0x35
            || (oldGrow&15) is <1 or >5 || (targetGrow&15) is <1 or >5 || (oldGrow>>4)!=(targetGrow>>4)
            || oldGrow==targetGrow || !catalog.SupportsBranch(job,(byte)(oldGrow&15)) || !catalog.SupportsBranch(job,(byte)(targetGrow&15)))
            throw new LocalSkillRuleException("Unsupported class replacement or changed awakening stage",7);
        LocalSkillsRules.Validate(profile.Skills);
        var initial=catalog.Initial(job);LocalSkillsRules.Validate(initial);
        var initialLevels=initial.ToDictionary(s=>s.Id,s=>s.Level);
        var oldGrants=catalog.AdvancementGrants(job,level,oldGrow).ToDictionary(s=>s.Id,s=>s.Level);
        var rows=new List<LocalLearnedSkill>();
        long sp=profile.Progression.Sp,tp=profile.Progression.Tp;
        foreach(var saved in profile.Skills)
        {
            var definition=Definition(saved.Id);
            if(definition.ExpertSkill){rows.Add(saved);continue;}
            int commonFree=Math.Max(definition.FreeLevel,initialLevels.GetValueOrDefault(saved.Id));
            int oldFree=Math.Max(commonFree,oldGrants.GetValueOrDefault(saved.Id));
            if(!definition.Purchasable && saved.Level>oldFree)
                throw new LocalSkillRuleException("Class replacement cannot account for special paid skill ranks",7);
            for(int rank=oldFree+1;rank<=saved.Level;rank++)
                if(definition.UsesTp)tp=checked(tp+definition.TpCost(rank));
                else sp=checked(sp+definition.Cost(rank,profile.Quests));
            // A branch grant is not a purchased rank. Remove it without any refund;
            // keep the original slot for the common portion of the same skill.
            int retained=Math.Min(saved.Level,commonFree);
            if(retained>0)rows.Add(saved with {Level=checked((byte)retained)});
        }
        if(tp>ushort.MaxValue)throw new LocalSkillRuleException("Class replacement refund exceeds TP wire capacity",18);
        if(sp>ushort.MaxValue)throw new LocalSkillRuleException("Class replacement refund exceeds SP wire capacity",18);
        var used=rows.Select(s=>s.Slot).ToHashSet();
        foreach(var grant in initial.Select(s=>new LocalSkillRequirement(s.Id,s.Level))
            .Concat(catalog.AdvancementGrants(job,level,targetGrow)))
        {
            var definition=Definition(grant.Id);
            if(grant.Level==0)throw new InvalidDataException("Invalid class replacement skill grant");
            int index=rows.FindIndex(s=>s.Id==grant.Id);
            if(index>=0)
            {
                if(rows[index].Level<grant.Level)rows[index]=rows[index] with {Level=grant.Level};
            }
            else
            {
                ushort slot=Allocate(definition.Active);used.Add(slot);rows.Add(new(grant.Id,grant.Level,slot));
            }
        }
        // Every retained rank is a proven free grant. Like Initial/Advance, these
        // grants do not purchase their prerequisites (actual job0 branch2 grants
        // skill18 without its purchase prerequisite41). Never add paid ranks to
        // satisfy a free grant; ordinary learning keeps its existing validation.
        var skills=rows.OrderBy(s=>s.Id).ToImmutableArray();LocalSkillsRules.Validate(skills);
        var duel=profile.DuelSkills is null?null:LocalSkillBuilds.Capture(Replace(job,level,LocalSkillBuilds.ForDuel(profile),targetGrow,catalog));
        var styles=profile.SkillStyles is {} style?style with {Other=LocalSkillStyles.CapturePage(Replace(job,level,LocalSkillStyles.Other(profile),targetGrow,catalog,skillMaster))}:null;
        return LocalAutomaticAwakeningRules.RestorePage(job,level,
            profile with {Skills=skills,Progression=profile.Progression with {GrowType=targetGrow,Sp=(ushort)sp,Tp=(ushort)tp},DuelSkills=duel,SkillStyles=styles},catalog,skillMaster);

        LocalSkillDefinition Definition(ushort id)
        {
            var definition=catalog.Get(job,id)??throw new LocalSkillRuleException("Replacement skill is absent from character job",7);
            LocalSkillsRules.ValidateDefinition(definition);return definition;
        }
        ushort Allocate(bool active)
        {
            if(active)for(ushort slot=0;slot<12;slot++)if(!used.Contains(slot))return slot;
            for(ushort slot=102;slot<=254;slot++)if(!used.Contains(slot))return slot;
            throw new LocalSkillRuleException("No learned skill slot is available",7);
        }
    }
}
