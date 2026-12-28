using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalQuestTicketCompletion(LocalCharacter Character,ImmutableArray<ushort> Completed,
    long Gold,ImmutableArray<LocalQuestItemRequirement> Titles)
{
    public ImmutableArray<LocalQuestItemRequirement> FunctionalItems {get;init;}=[];
}

/// <summary>Pure ticket policy over frozen quest metadata. Ordinary objectives,
/// material debits, experience and ordinary item rewards are deliberately absent.</summary>
public static class LocalQuestTicketRules
{
    // Native action130 checks the active/manual lists before sending507. Slot
    // qualification quests have a supported ticket path even when their ordinary
    // combat/material objective is unsupported. Project only eligible metadata;
    // this does not accept a quest, clear it, or authorize ordinary31/34.
    public static IEnumerable<ushort> EquipmentSlotCandidates(LocalCharacter c,ILocalQuestTicketCatalog catalog)
    {
        if(!c.Gameplay.Initialized||c.Job>16||c.Level==0)yield break;
        var state=c.Gameplay.Quests;
        foreach(var q in catalog.EquipmentSlotQuests)
        {
            if(!q.EquipmentSlotQuest||q.UnsupportedReason is not null||!q.ProhibitedFlags.IsEmpty
                ||q.Grade!="side"||q.Parent!=0||!q.Children.IsEmpty||!q.ConditionQuestHide.IsEmpty
                ||q.AdvancementChain!=0||q.AwakeningAward is not null||!q.SkillEffects.IsEmpty
                ||q.RewardType is not ("item" or "slot expansion")
                ||q.Id is 0 or >=30000||state.Cleared.GetValueOrDefault(q.Id)!=0)continue;
            if(c.Level<q.MinimumLevel||c.Level>q.MaximumLevel||q.Job>=0&&q.Job!=c.Job
                ||q.Grow>=0&&q.Grow!=(c.Gameplay.Progression.GrowType&15)
                ||q.GrowNumber>=0&&q.GrowNumber!=c.Gameplay.Progression.GrowType>>4
                ||!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(c))||q.NonTargets.Any(t=>t.Matches(c)))continue;
            if(!q.Required.IsEmpty&&!q.Required.Any(group=>!group.IsEmpty&&group.All(id=>state.Cleared.GetValueOrDefault(id)!=0))
                ||q.Answers.Any(a=>state.Cleared.GetValueOrDefault(a.Quest)!=a.Answer+1)
                ||q.Collisions.Any(id=>state.Cleared.GetValueOrDefault(id)!=0||state.Active.ContainsKey(id)))continue;
            yield return q.Id;
        }
    }

    public static LocalQuestTicketCompletion Complete(LocalCharacter character,LocalQuestTicketDefinition ticket,
        ImmutableArray<LocalQuestTicketQuestDefinition> definitions,ILocalSkillCatalog skills,CancellationToken token=default,bool skillMaster=false)
        =>Plan(character,ticket,definitions,skills,token,skillMaster);

    public static IEnumerable<ushort> ItemCandidates(LocalCharacter character,ILocalQuestTicketCatalog catalog,
        LocalAssetsSnapshot assets,Func<uint,LocalQuestTicketDefinition?> findPreparedTicket)
    {
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var projected=new HashSet<ushort>();
        var checkedTemplates=new HashSet<uint>();
        foreach(var source in LocalItemRules.All(assets))
        {
            uint template=source.Template.TemplateId;
            if(source.Template.Kind!=LocalItemKind.Stackable||source.Count==0||source.Attributes.Locked
                ||!LocalItemQuickSlots.OpenInventory(source,assets)||checkedTemplates.Contains(template)
                ||findPreparedTicket(template) is not {Kind:LocalQuestTicketKind.AnyQuest} ticket)continue;
            LocalQuestTicketCompletion plan;
            try
            {
                LocalQuestTicketExecutor.QualifySource(character,source,ticket,now);
                if(!checkedTemplates.Add(template))continue;
                plan=Plan(character,ticket,catalog.TicketQuests,null,default,preparedById:catalog.PreparedTicketsById);
            }
            catch(InvalidDataException){continue;}
            catch(OverflowException){continue;}
            foreach(ushort id in plan.Completed)
                if(ticket.Arguments.Contains(id)&&projected.Add(id))yield return id;
        }
    }

    // Action130 uses these existing IDs in N21 before it will send the use request.
    // The eligibility-only plan shares completion qualification, without applying
    // skill refunds or publishing its tentative character. It never accepts a quest.
    public static bool HasUsableUpperCoupon(LocalAssetsSnapshot? assets)
    {
        // The retired upper chain is a native coupon alias, not a fresh
        // ordinary fourth-step offer. Only project it for an owned usable source.
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return assets is not null&&LocalItemRules.All(assets).Any(item=>item.InstanceId!=Guid.Empty
            &&item.Template.TemplateId==490016791&&item.Template.Kind==LocalItemKind.Stackable&&item.Count>0
            &&LocalItemQuickSlots.OpenInventory(item,assets)&&LocalItemRules.OrdinaryNew(item)&&!item.Attributes.Locked
            &&!LocalFixedExpirationPolicy.IsExpired(item,now));
    }

    public static IEnumerable<ushort> DplCandidates(LocalCharacter character,ILocalQuestTicketCatalog catalog,LocalAssetsSnapshot? assets=null)
        =>DplCandidates(character,catalog,HasUsableUpperCoupon(assets));

    public static IEnumerable<ushort> DplCandidates(LocalCharacter character,ILocalQuestTicketCatalog catalog,bool upper)
    {
        if(character.Level<50)yield break;
        foreach(uint id in new uint[]{490016733,490016791})
        {
            if(id==490016791&&!upper)continue;
            var ticket=new LocalQuestTicketDefinition(id,LocalQuestTicketKind.AnyQuest,"",id==490016733?(byte)50:(byte)100,
                255,ushort.MaxValue,[],0,id==490016733?[6225,6226,6227,6228,6229,8725,8726]:[6410,6411,6412,6413],false,130);
            LocalQuestTicketCompletion plan;
            try{plan=Plan(character,ticket,catalog.TicketQuests,null,default,preparedById:catalog.PreparedTicketsById);}
            catch(InvalidDataException){continue;}
            foreach(ushort quest in plan.Completed)yield return quest;
        }
    }

    private static LocalQuestTicketCompletion Plan(LocalCharacter character,LocalQuestTicketDefinition ticket,
        ImmutableArray<LocalQuestTicketQuestDefinition> definitions,ILocalSkillCatalog? skills,CancellationToken token,bool skillMaster=false,
        IReadOnlyDictionary<ushort,LocalQuestTicketQuestDefinition>? preparedById=null)
    {
        token.ThrowIfCancellationRequested();
        if(!character.Gameplay.Initialized||character.Job>16||character.Level==0
            ||character.Gameplay.Progression.GrowType>>4>3||(character.Gameplay.Progression.GrowType&15)>5)
            throw new InvalidDataException("Quest ticket requires an initialized valid character");
        if(ticket.UnsupportedReason is {} unsupported)throw new InvalidDataException(unsupported);
        if(definitions.IsDefault||definitions.IsEmpty&&ticket.Kind!=LocalQuestTicketKind.LevelUp||definitions.Length>=30000
            ||preparedById is null&&(definitions.Any(q=>q is null||q.Id is 0 or >=30000)||definitions.Select(q=>q.Id).Distinct().Count()!=definitions.Length))
            throw new InvalidDataException("Quest ticket catalog is unavailable or invalid");
        bool jobAllowed=character.Job<16?(ticket.UsableJobs&(1<<character.Job))!=0:character.Job==16&&ticket.UsableJobs==ushort.MaxValue;
        bool jobImpossible=character.Job<16&&(ticket.ImpossibleJobs&(1<<character.Job))!=0;
        if(character.Level<ticket.MinimumLevel||character.Level>ticket.MaximumLevel
            ||!jobAllowed||jobImpossible
            ||ticket.UnableUseGrowTypes.Contains((character.Job,(byte)(character.Gameplay.Progression.GrowType&15))))
            throw new InvalidDataException("Quest ticket level or character branch does not match");
        if(ticket.Arguments.IsDefault)throw new InvalidDataException("Quest ticket arguments are unavailable");
        int stage=ticket.Kind switch
        {LocalQuestTicketKind.FirstAwakening=>1,LocalQuestTicketKind.SecondAwakening=>2,LocalQuestTicketKind.ThirdAwakening=>3,_=>0};
        if(stage!=0)
        {
            int branch=character.Gameplay.Progression.GrowType&15;
            if(character.Gameplay.Progression.GrowType>>4!=stage-1||character.Level<(stage==1?50:stage==2?75:100)
                ||(character.Job is 9 or 10?branch!=0:branch==0||skills is null||!skills.SupportsBranch(character.Job,(byte)branch)))
                throw new InvalidDataException("Awakening ticket requires the immediately preceding supported stage");
        }
        // These resources contain no target IDs and their text does not establish
        // a complete target set. Preserve the ticket rather than widen its scope.
        if(ticket.Kind==LocalQuestTicketKind.Assist)
            throw new InvalidDataException("Assist ticket has no proven target quest scope in the matched resources");
        if(ticket.Kind==LocalQuestTicketKind.All&&(ticket.TemplateId==490017395
            ||ticket.TemplateId==10319239&&!ticket.VerifiedPerfectAll110))
            throw new InvalidDataException("This all-quest ticket has no proven exact target scope in the matched resources");
        if(ticket.Kind==LocalQuestTicketKind.AnyQuest&&(ticket.Arguments.IsEmpty
            ||ticket.Arguments.Any(id=>id is 0 or >=30000)||ticket.Arguments.Distinct().Count()!=ticket.Arguments.Length))
            throw new InvalidDataException("Explicit quest ticket targets are invalid");
        int epicCap=character.Level;
        if(ticket.Kind==LocalQuestTicketKind.Epic)
        {
            if(ticket.Arguments.Length!=1||ticket.Arguments[0] is 0 or >255)
                throw new InvalidDataException("Epic ticket level bound is invalid");
            // The QA75 resource says Lv1..74; QA15/49 explicitly include15/49.
            epicCap=Math.Min(character.Level,ticket.Arguments[0]==75?74:checked((int)ticket.Arguments[0]));
        }
        var catalog=preparedById??definitions.ToDictionary(q=>q.Id);
        // This PVF retired6410..6412 but retained6413 as the upper-stage flag,
        // skill-discount effect and scroll reward. Do not fabricate the retired
        // quests or clear the replacement story12313. The latter collides with6413.
        bool legacyUpper=ticket.Kind==LocalQuestTicketKind.AnyQuest&&ticket.TemplateId==490016791
            &&ticket.Arguments.SequenceEqual(new uint[]{6410,6411,6412,6413})
            &&!catalog.ContainsKey(6410)&&!catalog.ContainsKey(6411)&&!catalog.ContainsKey(6412)
            &&catalog.GetValueOrDefault((ushort)6413) is {LegacyUpperAwakening:true};
        var explicitIds=ticket.Kind==LocalQuestTicketKind.AnyQuest?ticket.Arguments.Select(id=>(ushort)id).ToHashSet():[];
        bool Scope(LocalQuestTicketQuestDefinition q)=>ticket.Kind switch
        {
            LocalQuestTicketKind.FirstAwakening or LocalQuestTicketKind.SecondAwakening or LocalQuestTicketKind.ThirdAwakening
                =>q.AdvancementChain==stage+1||q.AwakeningAward?.Stage==stage,
            LocalQuestTicketKind.Quest or LocalQuestTicketKind.LevelUp=>q.Grade=="side",
            LocalQuestTicketKind.Achievement or LocalQuestTicketKind.Side=>q.Grade is "side" or "achievement",
            LocalQuestTicketKind.All=>q.Grade is "" or "normal" or "epic" or "side" or "achievement" or "common unique" or "realization",
            LocalQuestTicketKind.Epic=>q.Grade=="epic"&&q.MinimumLevel<=epicCap,
            LocalQuestTicketKind.Gm=>q.Grade=="epic"&&q.MinimumLevel<=90,
            _=>false
        };
        int scopeLevelCap=ticket.Kind==LocalQuestTicketKind.Epic?epicCap:ticket.Kind==LocalQuestTicketKind.Gm?Math.Min(90,(int)character.Level):character.Level;
        var scoped=ticket.Kind==LocalQuestTicketKind.AnyQuest
            ?explicitIds.Select(id=>catalog.GetValueOrDefault(id)).OfType<LocalQuestTicketQuestDefinition>():definitions.Where(Scope);
        // 同级先处理非觉醒阶段推进任务（如二觉 2/6~5/6、三觉卷轴 12313），再结算觉醒奖励。
        // 否则低 ID 觉醒终点（如 4929、5138、6423）会抢先改变觉醒阶段，导致同级前置和 12313/6413 折扣漏清。
        var candidates=scoped.OrderBy(q=>q.MinimumLevel)
            .ThenBy(q=>ticket.Kind==LocalQuestTicketKind.All&&q.AwakeningAward is not null)
            .ThenBy(q=>q.Id).ToArray();
        var selectedIds=candidates.Select(q=>q.Id).ToHashSet();
        var children=new Queue<ushort>(candidates.SelectMany(q=>q.Children));
        while(children.TryDequeue(out ushort childId))
        {
            token.ThrowIfCancellationRequested();
            if(selectedIds.Add(childId)&&catalog.TryGetValue(childId,out var child))
                foreach(ushort id in child.Children)children.Enqueue(id);
        }
        bool ignoresExternalPrerequisites=ticket.Kind is LocalQuestTicketKind.AnyQuest or LocalQuestTicketKind.Quest or LocalQuestTicketKind.LevelUp
            or LocalQuestTicketKind.FirstAwakening or LocalQuestTicketKind.SecondAwakening or LocalQuestTicketKind.ThirdAwakening
            // The verified perfect 110CN all-quest ticket is proven by its pinned
            // resource hash; it clears the whole ordinary mainline in one use, so a
            // later chapter must not stay blocked behind an unrelated earlier quest.
            or LocalQuestTicketKind.All;
        var current=character;var completed=new List<ushort>();long gold=0;
        var titles=new Dictionary<uint,uint>();

        bool Prerequisite(LocalCharacter c,ushort id)
        {
            if(c.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)return true;
            // An all-quest ticket clears its whole scope in one use, so a
            // prerequisite that this same ticket will also clear is satisfied by
            // that sweep. Rejecting it only because it is still pending would make
            // every chained chapter unreachable and leave almost nothing cleared.
            if(ticket.Kind==LocalQuestTicketKind.All&&selectedIds.Contains(id))return true;
            if(!ignoresExternalPrerequisites||selectedIds.Contains(id)||!catalog.TryGetValue(id,out var previous)
                ||previous.UnsupportedReason is not null||!previous.ProhibitedFlags.IsEmpty
                ||previous.AdvancementChain!=0||previous.AwakeningAward is not null)return false;
            // A ticket substitutes for an outside ordinary prerequisite; it
            // never adds that outside quest's completed flag or rewards.
            return c.Level>=previous.MinimumLevel&&c.Level<=previous.MaximumLevel&&(previous.Job<0||previous.Job==c.Job)
                &&(previous.Grow<0||previous.Grow==(c.Gameplay.Progression.GrowType&15))
                &&(previous.GrowNumber<0||previous.GrowNumber==c.Gameplay.Progression.GrowType>>4)
                &&(previous.Targets.IsEmpty||previous.Targets.Any(t=>t.Matches(c)))&&!previous.NonTargets.Any(t=>t.Matches(c))
                &&previous.Answers.All(a=>c.Gameplay.Quests.Cleared.GetValueOrDefault(a.Quest)==a.Answer+1)
                &&previous.Collisions.All(other=>c.Gameplay.Quests.Cleared.GetValueOrDefault(other)==0&&!c.Gameplay.Quests.Active.ContainsKey(other));
        }

        string? Qualification(LocalCharacter c,LocalQuestTicketQuestDefinition q,bool nested=false)
        {
            if(c.Level<q.MinimumLevel||q.MinimumLevel>scopeLevelCap||c.Level>q.MaximumLevel||q.Job>=0&&q.Job!=c.Job
                ||q.Grow>=0&&q.Grow!=(c.Gameplay.Progression.GrowType&15)
                ||q.AdvancementChain==0&&q.AwakeningAward is null&&q.GrowNumber>=0&&q.GrowNumber!=c.Gameplay.Progression.GrowType>>4
                ||!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(c))||q.NonTargets.Any(t=>t.Matches(c)))
                return "Quest ticket target character qualification does not match";
            if(q.UnsupportedReason is {} issue)return issue;
            if(ticket.Kind==LocalQuestTicketKind.LevelUp&&(q.Grade!="side"||q.AdvancementChain!=0||q.AwakeningAward is not null
                ||!q.SkillEffects.IsEmpty||q.EquipmentSlotQuest||q.RewardType is not ("" or "item")
                ||!q.CascadeClear.IsEmpty))
                return "Level tickets only clear ordinary side quests without functional advancement rewards";
            if((ticket.Kind is LocalQuestTicketKind.Achievement or LocalQuestTicketKind.Side)
                &&(q.AdvancementChain!=0||q.AwakeningAward is not null||!q.SkillEffects.IsEmpty||q.RewardType=="slot expansion"))
                return "Title-only quest tickets cannot award awakening, skills or equipment slots";
            if((ticket.Kind is LocalQuestTicketKind.Achievement or LocalQuestTicketKind.Side)&&AchievementExcluded(q.Name))
                return "Quest is excluded by achievement ticket resource text";
            if(q.ProhibitedFlags.Any(flag=>flag!="exposed by npc"||ticket.Kind is not (LocalQuestTicketKind.AnyQuest
                or LocalQuestTicketKind.FirstAwakening or LocalQuestTicketKind.SecondAwakening or LocalQuestTicketKind.ThirdAwakening)))
                return "Quest ticket target has excluded or unsupported metadata";
            if(q.Grade is not ("" or "normal" or "side" or "sub" or "epic" or "achievement" or "common unique" or "realization" or "system" or "episode"))
                return "Repeated or unknown quest grade cannot be ticket-completed";
            if(q.Collisions.Any(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0||c.Gameplay.Quests.Active.ContainsKey(id)))
                return "Quest ticket target collides with an active or completed choice";
            if(q.Answers.Any(a=>c.Gameplay.Quests.Cleared.GetValueOrDefault(a.Quest)!=a.Answer+1))
                return "Quest ticket target answer branch does not match";
            if(!(legacyUpper&&q.Id==6413)&&!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>Prerequisite(c,id))))
                return "Quest ticket prerequisite is not cleared";
            if(!nested&&q.Parent!=0)
            {
                if(!catalog.TryGetValue(q.Parent,out var parent))return "Quest ticket parent is unavailable";
                int at=parent.Children.IndexOf(q.Id);
                if(at<0||parent.Children.Take(at).Any(id=>c.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0))
                    return "Quest ticket parent or preceding child is not ready";
            }
            if(q.AdvancementChain!=0||q.AwakeningAward is not null)
                return LocalQuestAdvancement.AcceptanceIssue(c,Advancement(q));
            return null;
        }

        bool TryTree(LocalCharacter before,LocalQuestTicketQuestDefinition q,HashSet<ushort> visiting,
            List<LocalQuestTicketQuestDefinition> planned,out LocalCharacter after,bool nested=false)
        {
            token.ThrowIfCancellationRequested();after=before;
            if(before.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0)return true;
            if(!visiting.Add(q.Id)||visiting.Count>511||Qualification(before,q,nested) is not null)return false;
            var next=before;
            foreach(ushort id in q.Children)
            {
                if(next.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)continue;
                if(!catalog.TryGetValue(id,out var child)||child.Parent!=q.Id
                    ||!TryTree(next,child,visiting,planned,out next,true))return false;
            }
            // Children can change a choice, stage or collision. Recheck the
            // parent against that complete tentative tree before publishing it.
            if(Qualification(next,q,nested) is not null)return false;
            byte flag=1;
            if(next.Gameplay.Quests.Active.GetValueOrDefault(q.Id)?.Answer is {} answer)
            {
                if(q.QuestionChoices==0||answer>=q.QuestionChoices||answer>=255)
                    throw new InvalidDataException("Quest ticket has an invalid saved question answer");
                flag=checked((byte)(answer+1));
            }
            else if(q.ObjectiveType=="question"&&q.QuestionChoices==0)
                throw new InvalidDataException("Quest ticket question choices are unavailable");
            var cleared=next.Gameplay.Quests.Cleared.SetItem(q.Id,flag);
            var active=next.Gameplay.Quests.Active.Remove(q.Id);
            foreach(ushort id in q.CascadeClear)
            {
                if(id is 0 or >=30000||id==q.Id)throw new InvalidDataException("Quest ticket cascade identity is invalid");
                // A declared cascade is its own verified resource fact, even
                // when the former quest is no longer in the current quest index.
                if(cleared.GetValueOrDefault(id)==0)cleared=cleared.SetItem(id,1);
                active=active.Remove(id);
            }
            byte grow=q.AwakeningAward is null?next.Gameplay.Progression.GrowType:LocalQuestAdvancement.RewardGrowType(next,Advancement(q));
            var profile=next.Gameplay with {Quests=next.Gameplay.Quests with {Cleared=cleared,Active=active}};
            if(q.TpAward!=0)
                profile=profile with {Progression=profile.Progression with {Tp=checked((ushort)(profile.Progression.Tp+q.TpAward))}};
            if(skills is not null)
            {
                if(grow!=profile.Progression.GrowType)profile=LocalSkillsRules.Advance(next.Job,next.Level,profile,grow,skills);
                if(!q.SkillEffects.IsEmpty)profile=LocalSkillsRules.ApplyQuestEffects(next.Job,next.Level,next.Gameplay,profile,q.SkillEffects,skills,skillMaster);
            }
            after=next with {Gameplay=profile};planned.Add(q);visiting.Remove(q.Id);return true;
        }

        // Stable repeated passes resolve prerequisites without inventing an
        // ordinary objective completion, an active quest, or a combat receipt.
        bool changed;
        do
        {
            changed=false;
            foreach(var q in candidates)
            {
                token.ThrowIfCancellationRequested();
                if(current.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0)continue;
                if(ticket.Kind!=LocalQuestTicketKind.AnyQuest&&q.Parent!=0)continue;
                var planned=new List<LocalQuestTicketQuestDefinition>();
                if(!TryTree(current,q,[],planned,out var next))continue;
                foreach(var row in planned)
                {
                    completed.Add(row.Id);
                    foreach(ushort id in row.CascadeClear)
                        if(current.Gameplay.Quests.Cleared.GetValueOrDefault(id)==0&&!completed.Contains(id))completed.Add(id);
                    if(ticket.Kind==LocalQuestTicketKind.Quest)gold=checked(gold+row.GoldAward);
                    if(ticket.Kind is LocalQuestTicketKind.Achievement or LocalQuestTicketKind.Side)
                        foreach(var reward in row.RewardRows.Where(r=>row.TitleRewards.Contains(r.Item.Template)
                            &&(r.Job<0||r.Job==next.Job)&&(r.Grow<0||r.Grow==(next.Gameplay.Progression.GrowType&15))))
                            titles[reward.Item.Template]=checked(titles.GetValueOrDefault(reward.Item.Template)+reward.Item.Count);
                }
                current=next;changed=true;
            }
        }while(changed);
        if(completed.Count==0&&ticket.Kind!=LocalQuestTicketKind.LevelUp)throw new InvalidDataException("Quest ticket has no eligible unfinished target");
        if(stage!=0&&current.Gameplay.Progression.GrowType>>4!=stage)
            throw new InvalidDataException("Awakening ticket cannot complete the required stage from the matched quest resources");
        // Explicit resources reject unsupported matching targets even when a
        // different target was completed; no partial unsupported use is charged.
        if(ticket.Kind==LocalQuestTicketKind.AnyQuest)
            foreach(var q in candidates)
            {
                if(character.Gameplay.Quests.Cleared.GetValueOrDefault(q.Id)!=0
                    ||character.Level<q.MinimumLevel||character.Level>q.MaximumLevel
                    ||q.Job>=0&&q.Job!=character.Job||q.Grow>=0&&q.Grow!=(character.Gameplay.Progression.GrowType&15)
                    ||q.AdvancementChain==0&&q.AwakeningAward is null&&q.GrowNumber>=0
                        &&q.GrowNumber!=character.Gameplay.Progression.GrowType>>4
                    ||!q.Targets.IsEmpty&&!q.Targets.Any(t=>t.Matches(character))||q.NonTargets.Any(t=>t.Matches(character)))continue;
                if(q.UnsupportedReason is not null||q.ProhibitedFlags.Any(flag=>flag!="exposed by npc"))
                    throw new InvalidDataException("Explicit quest ticket includes an unsupported matching target");
            }
        return new(current,completed.Distinct().Order().ToImmutableArray(),gold,
            titles.OrderBy(p=>p.Key).Select(p=>new LocalQuestItemRequirement(p.Key,p.Value)).ToImmutableArray())
            {FunctionalItems=legacyUpper&&completed.Contains(6413)?catalog[6413].Rewards:[]};
    }

    private static LocalQuestDefinition Advancement(LocalQuestTicketQuestDefinition q)=>new(q.Id,LocalQuestKind.MeetNpc,-1,[],q.Hash,
        q.MinimumLevel,q.MaximumLevel,q.Job,q.Grow,q.GrowNumber,q.Grade,q.Parent,q.Required,q.Answers,q.Collisions,q.Targets,q.NonTargets,
        q.Children,[],[],q.AwakeningAward){AdvancementChain=q.AdvancementChain};

    // The coupon descriptions predate the present quest index. Keep their
    // named exclusions as a conservative local policy; do not fabricate missing
    // historical quest IDs or reuse action110's unrelated649/650 table.
    private static bool AchievementExcluded(string name)
    {
        string[] excluded=["向阿尔伯特学技能","死神的气息","穿戴辅助装备","佩戴魔法石","梅尔文的高科技",
            "班图族的角质项链","深海项链","狙击镜的威力","不灭之王波罗丁","二次觉醒 - 龙跃武器",
            "铁鳞海贼团","开启远古地下城之门","镇魂曲","异界初体验","[勇者]","[异次元裂缝]",
            "[深渊派对]","[盾牌]","贪食之巨兽","风卷流云"];
        return excluded.Any(value=>name.Contains(value,StringComparison.Ordinal));
    }
}
