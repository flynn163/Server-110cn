using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Skip eligibility is independent of whether this server implements the normal
// objective/reward. It never authorizes normal completion or a reward claim.
public sealed record LocalPastQuestDefinition(ushort Id,byte Level,int Job,int Grow,int Awakening,bool Epic,
    ushort Parent,ImmutableArray<ushort> Children,ImmutableArray<ImmutableArray<ushort>> Required,
    ImmutableArray<(ushort Quest,byte Answer)> Answers,ImmutableArray<ushort> Collisions,
    ImmutableArray<LocalQuestTarget> Targets,ImmutableArray<LocalQuestTarget> NonTargets,string Hash)
{
    public byte QuestionChoices {get;init;}
}
public interface ILocalPastQuestCatalog
{
    ImmutableArray<LocalPastQuestDefinition> PastQuests {get;}
}
public sealed record LocalPastQuestsCommand(bool Preview,uint Target=0) : SessionCommand;
public sealed record LocalQuestSkipByButtonCommand(uint GroupId,uint StartQuestId,uint EndQuestId) : SessionCommand;
public sealed record LocalGmQuestChapterCommand(string Account,ushort Character,string ChapterKey,Guid OperationId,string Reason) : SessionCommand;
public sealed record Client110MainlineChapter(string Key,string Label,ushort StopAtQuestId,ushort NextStartQuestId,string Summary);

public static class LocalPastQuestsRules
{
    public static readonly ImmutableArray<Client110MainlineChapter> Client110MainlineChapters=
    [
        new("complete_active","⚡ 一键完成可清理的已接任务 (防卡死应急)",0,0,"仅将可应急清除的进行中任务标记为已完成并同步刷新；成长指南及觉醒、转职、技能、TP、副职业/宠物进阶等需正常结算的任务保留且不发奖励"),
        new("lv109_done","直达 Lv.110 机械七战神起点 (Q13721)",13488,13721,"清空 Lv.1~109 全部过去主线，直接开启 110 级第一章：机械七战神实验室"),
        new("meister_done","直达 伊斯大陆主线起点 (Q13735)",13734,13735,"清完机械七战神主线，直接开启 失落之地：伊斯大陆 主线"),
        new("ispins_done","直达 机械崛起 / 巴卡尔主线起点 (Q21004)",13763,21004,"清完伊斯大陆主线，直接开启 机械崛起：开战 / 巴卡尔攻坚战 主线"),
        new("bakal_done","直达 次元回廊主线起点 (Q21054)",21019,21054,"清完巴卡尔主线（解锁巴卡尔外传与频道），开启 大魔法师的次元回廊 主线"),
        new("cloister_done","直达 神界：晴烟主线起点 (Q21290)",21092,21290,"清完次元回廊主线，直接开启 神界：晴烟 / 白云溪谷 / 索利达里斯 主线"),
        new("seon_done","直达 幽暗岛主线起点 (Q21276)",21237,21276,"清完神界晴烟主线（解锁白云/索利达里斯/仲裁者），开启 幽暗岛 主线"),
        new("all_110_done","一键全清 110 级全部主线 (至 Q21284)",21284,0,"清空全部 110 级主线至幽暗岛终章，全开 110 级所有团本、军团与版本外传")
    ];

    public static Client110MainlineChapter? FindClient110Chapter(string? key)
        =>string.IsNullOrWhiteSpace(key)?null:Client110MainlineChapters.FirstOrDefault(c=>string.Equals(c.Key,key.Trim(),StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the administrative emergency clear must leave an active quest untouched.
    /// These quests have progression or skill/TP settlement beyond a cleared flag. Unknown
    /// definitions are also retained because their side effects cannot be ruled out.
    /// Growth guides remain managed by their normal synchronization and are never bulk-cleared.
    /// </summary>
    public static bool IsEmergencyClearProtected(LocalQuestDefinition? quest)
        => quest is null || LocalQuestsRules.IsGrowthGuide(quest)
            || quest.AdvancementChain!=0 || quest.AwakeningAward is not null
            || quest.ExpertJobAward!=0 || quest.TpAward!=0 || quest.CreatureEvolutionAward!=0
            || !quest.SkillEffects.IsEmpty;

    public static LocalCharacter CompleteActiveQuests(LocalCharacter character,ILocalQuestCatalog? quests=null)
    {
        if(!character.Gameplay.Initialized)throw new InvalidDataException("请先用角色进入游戏初始化后再执行任务清理");
        if(character.Gameplay.Quests.Active.IsEmpty)return character;
        var flags=character.Gameplay.Quests.Cleared.ToBuilder();
        var keptActive=ImmutableDictionary.CreateBuilder<ushort,LocalActiveQuest>();
        bool changed=false;
        foreach(var (id,progress) in character.Gameplay.Quests.Active)
        {
            if(quests is not null&&IsEmergencyClearProtected(quests.Get(id)))
            {
                keptActive[id]=progress;
                continue;
            }
            byte answer=progress.Answer is {} selected?checked((byte)(selected+1)):(byte)1;
            flags[id]=answer;
            changed=true;
        }
        return !changed?character:character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=flags.ToImmutable(),Active=keptActive.ToImmutable()}}};
    }

    public static LocalCharacter AdvanceToChapter(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,ushort stopAtInclusiveId,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<100)throw new InvalidDataException("110 级主线章节定位需要角色已初始化且等级 >= 100");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        if(!catalog.TryGetValue(stopAtInclusiveId,out _))
            throw new InvalidDataException($"目标主线终点任务 Q{stopAtInclusiveId} 不在当前任务目录中");

        // 1. 先桥接 100 级关键前置，并按标准规则清完所有低于当前等级的过去主线（Lv.1~109）
        var current=character;
        var baseFlags=current.Gameplay.Quests.Cleared.ToBuilder();
        bool prereqChanged=false;
        foreach(ushort prereqId in LocalQuestsRules.Client110Level100PrerequisiteQuests)
        {
            if(baseFlags.GetValueOrDefault(prereqId)==0){baseFlags[prereqId]=1;prereqChanged=true;}
        }
        if(prereqChanged)
            current=current with {Gameplay=current.Gameplay with {Quests=current.Gameplay.Quests with {Cleared=baseFlags.ToImmutable()}}};
        current=Complete(current,definitions,token);

        return MarkChapter(character,current,catalog,0,stopAtInclusiveId,token);
    }

    public static LocalCharacter SkipEpicChapter(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,
        ushort startQuestId,ushort endQuestId,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<17)throw new InvalidDataException("Quest skip requires initialized gameplay and level17");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        if(endQuestId is 0 or >=30000||!catalog.TryGetValue(endQuestId,out var endDef)||!endDef.Epic)
            throw new InvalidDataException($"Target skip quest Q{endQuestId} is not a valid epic quest");
        if(startQuestId!=0&&(!catalog.TryGetValue(startQuestId,out var startDef)||!startDef.Epic))
            throw new InvalidDataException($"Start skip quest Q{startQuestId} is not a valid epic quest");

        return MarkChapter(character,character,catalog,startQuestId,endQuestId,token);
    }

    private static LocalCharacter MarkChapter(LocalCharacter character,LocalCharacter current,
        IReadOnlyDictionary<ushort,LocalPastQuestDefinition> catalog,ushort startQuestId,ushort endQuestId,CancellationToken token)
    {
        bool BranchMatches(LocalPastQuestDefinition q)=>(q.Job<0||q.Job==character.Job)
            &&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
            &&(q.Awakening<0||q.Awakening==(character.Gameplay.Progression.GrowType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character));

        var flags=current.Gameplay.Quests.Cleared.ToBuilder();
        if(character.Level>=100)
        {
            foreach(ushort prereqId in LocalQuestsRules.Client110Level100PrerequisiteQuests)
                if(flags.GetValueOrDefault(prereqId)==0)flags[prereqId]=1;
        }
        var visited=ImmutableHashSet<ushort>.Empty;
        var answers=ImmutableDictionary<ushort,byte>.Empty;
        var original=character.Gameplay.Quests;
        int visits=0;

        bool ReserveAnswers(LocalPastQuestDefinition route)
        {
            foreach(var (question,choice) in route.Answers)
            {
                if(question is 0 or >=30000||choice==byte.MaxValue)
                    throw new InvalidDataException("Invalid chapter answer prerequisite");
                byte saved=original.Cleared.GetValueOrDefault(question);
                if(saved!=0&&saved!=choice+1
                    ||original.Active.GetValueOrDefault(question)?.Answer is {} selected&&selected!=choice
                    ||answers.TryGetValue(question,out byte required)&&required!=choice+1)return false;
                answers=answers.SetItem(question,(byte)(choice+1));
            }
            return true;
        }

        bool MarkGroup(ImmutableArray<ushort> group,bool alternative)
        {
            // Reserve every direct answer before descending into a sibling's earlier
            // story merges. For example Q12167 can require Q3873 alongside Q21089.
            foreach(ushort id in group)
            {
                if(!catalog.TryGetValue(id,out var q)||!BranchMatches(q))
                {
                    if(alternative&&flags.GetValueOrDefault(id)==0)return false;
                    continue;
                }
                if(alternative&&flags.GetValueOrDefault(id)==0
                    &&q.Collisions.Any(other=>flags.GetValueOrDefault(other)!=0||original.Active.ContainsKey(other)))return false;
                if(!ReserveAnswers(q))return false;
            }
            foreach(ushort id in group)if(!MarkAncestors(id))return false;
            return true;
        }

        bool MarkRequired(LocalPastQuestDefinition def)
        {
            if(def.Required.IsEmpty)return true;
            if(def.Required.Length==1)return MarkGroup(def.Required[0],false);
            var completed=def.Required.FirstOrDefault(g=>g.All(id=>flags.GetValueOrDefault(id)!=0));
            if(!completed.IsDefault)return MarkGroup(completed,false);

            // An eligible first step can still end at an incompatible earlier fork.
            // Restore all provisional state before attempting the next PVF group.
            var before=flags.ToImmutable();
            var seen=visited;
            var constraints=answers;
            foreach(var group in def.Required)
            {
                if(MarkGroup(group,true))return true;
                flags=before.ToBuilder();
                visited=seen;
                answers=constraints;
            }
            // Northmyre Q21095 also lists awakening award quests which deliberately
            // do not enter PastQuests. Rejoin at the common Q3355 story only.
            return def.Id==21095&&catalog.ContainsKey(3355)&&def.Required.Any(g=>g is [21096])
                &&def.Required.All(g=>g.Length==1&&(!catalog.TryGetValue(g[0],out var q)||!BranchMatches(q)))
                &&MarkAncestors(3355);
        }

        bool MarkAncestors(ushort id)
        {
            token.ThrowIfCancellationRequested();
            if(id is 0 or >=30000||visited.Contains(id))return true;
            // Bound retries as well as distinct visits within the native quest space.
            if(++visits>=30000)throw new InvalidDataException("Chapter prerequisite search exceeds native bounds");
            visited=visited.Add(id);
            if(catalog.TryGetValue(id,out var def)&&BranchMatches(def))
            {
                if(!ReserveAnswers(def)||!MarkRequired(def))return false;
                foreach(var ans in def.Answers)if(!MarkAncestors(ans.Quest))return false;
                foreach(ushort childId in def.Children)if(!MarkAncestors(childId))return false;
            }
            if(flags.GetValueOrDefault(id)==0)flags[id]=1;
            return true;
        }

        if(startQuestId!=0&&!MarkAncestors(startQuestId)||!MarkAncestors(endQuestId))
            throw new InvalidDataException("Chapter has no matching prerequisite route");
        // Use the original state. Complete() may have supplied a first-choice default during this same GM operation.
        foreach(ushort id in visited)
        {
            byte saved=original.Cleared.GetValueOrDefault(id);
            if(original.Active.GetValueOrDefault(id)?.Answer is {} selected)
            {
                if(!catalog.TryGetValue(id,out var rule)||selected>=rule.QuestionChoices||saved!=0&&saved!=selected+1)
                    throw new InvalidDataException("Chapter has an invalid saved answer");
                saved=(byte)(selected+1);
            }
            if(answers.TryGetValue(id,out byte required))
            {
                if(saved!=0&&saved!=required)
                    throw new InvalidDataException("Chapter conflicts with a saved answer");
                if(catalog.TryGetValue(id,out var question)&&question.QuestionChoices>0&&required>question.QuestionChoices)
                    throw new InvalidDataException("Chapter requires an unavailable answer");
                flags[id]=required;
            }
            else if(saved!=0)flags[id]=saved;
        }
        var nextCleared=flags.ToImmutable();
        var nextActive=current.Gameplay.Quests.Active;
        foreach(ushort activeId in nextActive.Keys.ToArray())
            if(nextCleared.GetValueOrDefault(activeId)!=0)nextActive=nextActive.Remove(activeId);
        if(ReferenceEquals(nextCleared,character.Gameplay.Quests.Cleared)&&ReferenceEquals(nextActive,character.Gameplay.Quests.Active))
            return character;
        return current with {Gameplay=current.Gameplay with {Quests=current.Gameplay.Quests with {Cleared=nextCleared,Active=nextActive}}};
    }

    public static LocalCharacter Complete(LocalCharacter character,ImmutableArray<LocalPastQuestDefinition> definitions,CancellationToken token)
    {
        if(!character.Gameplay.Initialized||character.Level<17)throw new InvalidDataException("Past quests require initialized gameplay and level17");
        if(definitions.IsDefault||definitions.Length>=30000)throw new InvalidDataException("Past quest catalog is unavailable or exceeds native bounds");
        var catalog=definitions.ToDictionary(q=>q.Id);
        var flags=character.Gameplay.Quests.Cleared.ToBuilder();var removed=new HashSet<ushort>();
        bool Matches(LocalPastQuestDefinition q)=>q.Level<character.Level
            &&(q.Job<0||q.Job==character.Job)&&(q.Grow<0||q.Grow==(character.Gameplay.Progression.GrowType&15))
            &&(q.Awakening<0||q.Awakening==(character.Gameplay.Progression.GrowType>>4))
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(character)))&&!q.NonTargets.Any(t=>t.Matches(character));
        bool AddTree(LocalPastQuestDefinition q,Dictionary<ushort,byte> tree,HashSet<ushort> visiting)
        {
            byte Flag(ushort id)=>flags.GetValueOrDefault(id,tree.GetValueOrDefault(id));
            if(q.Id is 0 or >=30000||!Matches(q)||!visiting.Add(q.Id))return false;
            if(q.Collisions.Any(id=>Flag(id)!=0||character.Gameplay.Quests.Active.ContainsKey(id)))return false;
            if(q.Answers.Any(a=>Flag(a.Quest)!=a.Answer+1))return false;
            if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>Flag(id)!=0)))return false;
            foreach(ushort id in q.Children)
            {
                if(Flag(id)!=0)continue;
                if(!catalog.TryGetValue(id,out var child)||child.Parent!=q.Id||!AddTree(child,tree,visiting))return false;
            }
            byte answer=1;
            if(character.Gameplay.Quests.Active.GetValueOrDefault(q.Id)?.Answer is {} selected)
            {
                if(q.QuestionChoices==0||selected>=q.QuestionChoices)throw new InvalidDataException("Past quest has an invalid saved answer");
                answer=checked((byte)(selected+1));
            }
            visiting.Remove(q.Id);tree.Add(q.Id,answer);return true;
        }
        // Local skip policy: preserve previous choices; an unanswered question
        // takes its first branch (clearflag1). Never grant EXP/items/class changes.
        bool changed;
        do
        {
            changed=false;
            foreach(var q in definitions)
            {
                token.ThrowIfCancellationRequested();
                if(!q.Epic||q.Parent!=0||flags.GetValueOrDefault(q.Id)!=0||!Matches(q))continue;
                if(!q.Required.IsEmpty&&!q.Required.Any(group=>group.All(id=>flags.GetValueOrDefault(id)!=0)))continue;
                var tree=new Dictionary<ushort,byte>();
                if(!AddTree(q,tree,[]))continue;
                foreach(var pair in tree){flags[pair.Key]=pair.Value;removed.Add(pair.Key);}changed=true;
            }
        }while(changed);
        return removed.Count==0?character:character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=flags.ToImmutable(),Active=character.Gameplay.Quests.Active.RemoveRange(removed)}}};
    }

    /// <summary>
    /// 跳过主线时（完成过去任务 / 跳过按钮 / GM 章节定位），若本次新跳过的任务本应发放
    /// 无时限任务栏道具（slot 177..232），且后续尚未完成的同分支主线任务仍需要该道具作为
    /// 交付材料，则按“净产出与后续需求的较小值减去当前持有量”补发差额，防止任务链卡死
    /// （例如跳过 18 级「水晶净化」漏发 10165054 净化结晶导致 21 级「莎兰的建议」无法提交）。
    /// </summary>
    public static ImmutableArray<LocalAssetGrant> PlanSkippedChainQuestItemGrants(
        LocalCharacter beforeCharacter,
        LocalCharacter afterCharacter,
        LocalAssetsSnapshot beforeAssets,
        ILocalQuestCatalog quests,
        Func<uint,LocalItemTemplate?>? items)
    {
        if(items is null)return [];
        var beforeCleared=beforeCharacter.Gameplay.Quests.Cleared;
        var afterCleared=afterCharacter.Gameplay.Quests.Cleared;
        var newlySkipped=new List<ushort>();
        foreach(var pair in afterCleared)
            if(pair.Value!=0&&beforeCleared.GetValueOrDefault(pair.Key)==0)
                newlySkipped.Add(pair.Key);
        if(newlySkipped.Count==0)return [];

        byte packed=afterCharacter.Gameplay.Progression.GrowType;
        int grow=packed&15;
        int awakening=packed>>4;
        bool MatchesRewardRow(LocalQuestRewardRow r)=>r.Job==-1||r.Job==afterCharacter.Job&&(r.Grow==-1||r.Grow==grow);

        var produced=new Dictionary<uint,ulong>();
        var consumed=new Dictionary<uint,ulong>();
        foreach(ushort id in newlySkipped)
        {
            if(quests.Get(id) is not {} q)continue;
            var fixedRewards=q.RewardRows.IsEmpty
                ?q.Rewards
                :q.RewardRows.Where(MatchesRewardRow).Select(r=>r.Item).ToImmutableArray();
            foreach(var reward in fixedRewards)
                produced[reward.Template]=checked(produced.GetValueOrDefault(reward.Template)+reward.Count);
            foreach(var material in q.Materials)
                consumed[material.Template]=checked(consumed.GetValueOrDefault(material.Template)+material.Count);
        }

        var candidates=new Dictionary<uint,(LocalItemTemplate Template,ulong NetProduced)>();
        foreach(var pair in produced)
        {
            ulong spent=consumed.GetValueOrDefault(pair.Key);
            if(pair.Value<=spent)continue;
            var template=items(pair.Key);
            if(template is null||template.TemplateId!=pair.Key||template.Kind!=LocalItemKind.Stackable
                ||template.FirstBagSlot!=177||template.LastBagSlot!=232
                ||template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0
                ||template.DailyDeletion||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion
                ||!LocalItemRules.ValidTemplate(template))
                continue;
            candidates[pair.Key]=(template,pair.Value-spent);
        }
        if(candidates.Count==0)return [];

        bool BranchMatches(LocalQuestDefinition q)=>(q.Job<0||q.Job==afterCharacter.Job)
            &&(q.Grow<0||q.Grow==grow)
            &&(q.GrowNumber<0||q.GrowNumber==awakening)
            &&(q.Targets.IsEmpty||q.Targets.Any(t=>t.Matches(afterCharacter)))
            &&!q.NonTargets.Any(t=>t.Matches(afterCharacter))
            // Future prerequisites and unanswered choices may still become available.
            // Only committed clears can permanently disqualify a remaining branch.
            &&(q.Parent==0||afterCleared.GetValueOrDefault(q.Parent)==0)
            &&!q.Collisions.Any(id=>afterCleared.GetValueOrDefault(id)!=0)
            &&!q.Answers.Any(a=>afterCleared.TryGetValue(a.Quest,out byte flag)&&flag!=0&&flag!=a.Answer+1);

        var neededByRemaining=new Dictionary<uint,ulong>();
        foreach(var q in quests.All)
        {
            if(q.Grade is not ("epic" or "sub")||q.Materials.IsEmpty)continue;
            if(afterCleared.GetValueOrDefault(q.Id)!=0||!BranchMatches(q))continue;
            foreach(var material in q.Materials)
            {
                if(candidates.ContainsKey(material.Template))
                    neededByRemaining[material.Template]=checked(neededByRemaining.GetValueOrDefault(material.Template)+material.Count);
            }
        }
        if(neededByRemaining.Count==0)return [];

        var held=new Dictionary<uint,ulong>();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var item in LocalItemRules.All(beforeAssets))
        {
            // Locked stock can be unlocked later. Expired stock cannot be handed in.
            if(item.Location==0&&candidates.ContainsKey(item.Template.TemplateId)&&!LocalFixedExpirationPolicy.IsExpired(item,now))
                held[item.Template.TemplateId]=checked(held.GetValueOrDefault(item.Template.TemplateId)+item.Count);
        }

        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(uint templateId in candidates.Keys.Order())
        {
            var (template,netProduced)=candidates[templateId];
            ulong needed=neededByRemaining.GetValueOrDefault(templateId);
            ulong target=Math.Min(netProduced,needed);
            ulong existing=held.GetValueOrDefault(templateId);
            if(target<=existing)continue;
            // PlanChange splits the full quantity across stacks or rejects the entire skip.
            // Truncating to one stack would commit the producer's clear flag permanently.
            if(target-existing>uint.MaxValue)throw new InvalidDataException("Skipped quest item grant exceeds the supported quantity");
            grants.Add(new(template,(uint)(target-existing),new(0,0)));
        }
        return grants.ToImmutable();
    }
}

internal static class LocalPastQuestsExecutor
{
    private static LocalAssetsSnapshot PlanAssetsWithChainQuestItems(
        string source,
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter beforeCharacter,
        LocalCharacter afterCharacter,
        ILocalQuestCatalog quests,
        Func<uint,LocalItemTemplate?>? items)
    {
        var grants=LocalPastQuestsRules.PlanSkippedChainQuestItemGrants(beforeCharacter,afterCharacter,before,quests,items);
        if(grants.IsEmpty)return before;
        string key=$"past-quest-items:{source}:{account.OwnerGuid:N}:{account.Epoch}:{afterCharacter.Id}:{before.Revision+1}";
        var summary=grants.Select(g=>new {g.Template.TemplateId,g.Count}).ToArray();
        string input=JsonSerializer.Serialize(new {Source=source,Character=afterCharacter.Id,Items=summary});
        string result=JsonSerializer.Serialize(new {Granted=summary});
        return LocalAssetMutations.PlanChange(account,before,[],grants,new(),new(key,input,result),afterCharacter);
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(LocalPastQuestsCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token,Func<uint,LocalItemTemplate?>? items=null)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalPastQuests",new LocalGameplayOutcome(status,account,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Past quest owner expired");
        if(command.Target!=0||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Past quests require a ready town and the level-based target");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
            var selected=account.Selected!;
            var character=LocalPastQuestsRules.Complete(selected,catalog.PastQuests,token);
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))
                LocalQuestsRules.ValidateActive(quests.Get(id)??throw new InvalidDataException("Active past quest definition is unavailable"),selected.Gameplay.Quests.Active[id]);
            if(command.Preview||ReferenceEquals(character,selected))
                return new("LocalPastQuests",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var nextAssets=PlanAssetsWithChainQuestItems("past",account,before,selected,character,quests,items);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,nextAssets,token);
            try{return new("LocalPastQuests",Prepared:new LocalGameplayPrepared(write,account,before,character,nextAssets,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Past quest lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }

    internal static async ValueTask<CommandEffect> ExecuteChapterAsync(LocalGmQuestChapterCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token,Func<uint,LocalItemTemplate?>? items=null)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalGmQuestChapter",new LocalGameplayOutcome(status,account,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Quest chapter owner expired");
        if(account.Selected is not { } selected || account.Account!=command.Account || selected.Id!=command.Character)
            return Reject(LocalGameplayStatus.Rejected,"Target character is not currently selected by this session");
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"请让角色处于城镇安全区后再执行主线章节定位");
        var chapter=LocalPastQuestsRules.FindClient110Chapter(command.ChapterKey);
        if(chapter is null)return Reject(LocalGameplayStatus.Rejected,"未知的 110 级主线章节键名");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalCharacter character;
            if(string.Equals(chapter.Key,"complete_active",StringComparison.OrdinalIgnoreCase))
            {
                character=LocalPastQuestsRules.CompleteActiveQuests(selected,quests);
            }
            else
            {
                if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
                character=LocalPastQuestsRules.AdvanceToChapter(selected,catalog.PastQuests,chapter.StopAtQuestId,token);
            }
            if(ReferenceEquals(character,selected))
                return new("LocalGmQuestChapter",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Reason:chapter.Label,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var nextAssets=PlanAssetsWithChainQuestItems("chapter",account,before,selected,character,quests,items);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,nextAssets,token);
            try{return new("LocalGmQuestChapter",Prepared:new LocalGameplayPrepared(write,account,before,character,nextAssets,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Reason:chapter.Label,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Quest chapter lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }

    internal static async ValueTask<CommandEffect> ExecuteSkipByButtonAsync(LocalQuestSkipByButtonCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,CancellationToken token,Func<uint,LocalItemTemplate?>? items=null)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var old=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string reason)=>new("LocalQuestSkipByButton",new LocalGameplayOutcome(status,account,old,Reason:reason,Error:0x0155));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost,"Quest skip owner expired");
        if(command.StartQuestId>=30000||command.EndQuestId is 0 or >=30000
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Quest skip requires a ready town and valid epic target");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            if(quests is not ILocalPastQuestCatalog catalog)throw new InvalidDataException("Past quest catalog is not prepared");
            var selected=account.Selected!;
            var character=LocalPastQuestsRules.SkipEpicChapter(selected,catalog.PastQuests,(ushort)command.StartQuestId,(ushort)command.EndQuestId,token);
            if(ReferenceEquals(character,selected))
                return new("LocalQuestSkipByButton",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true));
            var replay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in selected.Gameplay.Quests.Active.Keys.Except(character.Gameplay.Quests.Active.Keys))replay=replay.Forget(id);
            var nextAssets=PlanAssetsWithChainQuestItems("skip-button",account,before,selected,character,quests,items);
            var write=await store.PrepareGameplayChangeAsync(account,before,character,nextAssets,token);
            try{return new("LocalQuestSkipByButton",Prepared:new LocalGameplayPrepared(write,account,before,character,nextAssets,
                (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Completed,a,b,Apply:true){QuestReplay=replay}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost,"Quest skip lease lost");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
    }
}
