using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalLevelTicketDefinition(LocalItemTemplate Template,byte MaximumLevel,uint CooldownMilliseconds);
public interface ILocalLevelTicketCatalog {LocalLevelTicketDefinition? GetLevelTicket(uint template);}
public sealed record LocalLevelTicketCommand(ushort Sequence,ushort Slot,byte List):SessionCommand;
public sealed record LocalLevelTicketReplay(string Scene,LocalLevelTicketCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalLevelTicketOutcome(LocalExperienceItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalLevelTicketReplay? Replay=null,uint Experience=0,ushort Sp=0,ushort Tp=0,
    LocalQuestAcceptReplay? QuestReplay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalExperienceItemStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay,QuestReplay??LocalQuestAcceptReplay.For(Account,null)]:[];
}

public sealed class LocalLevelTicketExecutor(ILocalAssetsStore store,ILocalLevelTicketCatalog catalog,
    ILocalQuestTicketCatalog quests,ILocalProgressionCatalog progression,ILocalSkillCatalog skills,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLevelTicketCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalExperienceItemStatus result,string? reason=null)=>new("LocalLevelTicket",new LocalLevelTicketOutcome(result,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalExperienceItemStatus.LeaseLost);
        try
        {
            var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
            var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
            if(!LocalAssetsRules.CanMove(account,run,recovery)||!LocalPotionRules.CanUse(account,run,recovery,settlement))
                throw new InvalidDataException("Level ticket requires a living character in a ready town");
            assets=await LocalConsumableUse.ReadAsync(store,account,assets,token);
            string scene=LocalExperienceItemRules.Scene(account);
            if(context.Snapshot.Get<LocalLevelTicketReplay>() is {} replay&&replay.Request==use
                &&LocalConsumableUse.MatchesReplay(assets,scene,replay.Scene,replay.Revision,replay.AccountRevision))
                return Reject(LocalExperienceItemStatus.Replay);
            var source=LocalConsumableUse.Source(assets,use.List,use.Slot,"Level ticket source is empty");
            var definition=catalog.GetLevelTicket(source.Template.TemplateId)??throw new InvalidDataException("Level ticket resource is not supported");
            var character=account.Selected!;
            long threshold=progression.ThresholdForNext(character.Level);
            ulong saved=character.Gameplay.Progression.Experience;
            if(threshold<=0||saved>=(ulong)threshold||(ulong)threshold-saved>int.MaxValue)
                throw new InvalidDataException("Level ticket experience delta is outside its native range");
            uint award=(uint)((ulong)threshold-saved);
            var expDefinition=new LocalExperienceItemDefinition(definition.Template,LocalExperienceItemKind.Fixed,award,[],
                definition.MaximumLevel,definition.CooldownMilliseconds,null,["village","seria room"]);
            // Reuse the complete consumable source, lifetime, cooldown and growth
            // validation. The native reference is an internal adapter, not C410 data.
            var plan=LocalExperienceItemRules.PlanGrowth(account,assets,new(use.Sequence,use.Slot,use.List,1,source.Template.TemplateId),
                expDefinition,progression,skills,towns,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),token,run,recovery,settlement);
            if(plan.Character.Level!=character.Level+1||plan.Character.Gameplay.Progression.Experience!=(ulong)threshold)
                throw new InvalidDataException("Level ticket must reach exactly the next level");
            // Select quests using the old level. New-level quests remain available;
            // ordinary quest EXP, gold and items are never awarded by this action.
            var questPlan=LocalQuestTicketRules.Complete(character,new(definition.Template.TemplateId,LocalQuestTicketKind.LevelUp,
                definition.Template.ResourceHash,definition.Template.MinimumLevel,definition.MaximumLevel,definition.Template.UsableJobs,
                [],0,[],false,39),quests.TicketQuests,skills,token);
            var profile=plan.Character.Gameplay with {Quests=questPlan.Character.Gameplay.Quests};
            var next=plan.Character with {Gameplay=profile};
            ushort sp=checked((ushort)(next.Gameplay.Progression.Sp-character.Gameplay.Progression.Sp));
            ushort tp=checked((ushort)(next.Gameplay.Progression.Tp-character.Gameplay.Progression.Tp));
            var planned=LocalConsumableUse.Plan(account,assets,plan.Source,next);
            var questReplay=LocalQuestAcceptReplay.For(account,context.Snapshot.Get<LocalQuestAcceptReplay>());
            foreach(ushort id in questPlan.Completed)questReplay=questReplay.Forget(id);
            return await LocalConsumableUse.PrepareAsync(store,account,assets,next,planned,null,
                (saved,items)=>new LocalLevelTicketOutcome(LocalExperienceItemStatus.Used,saved,items,
                    Replay:new(scene,use,items.Revision,items.AccountRevision),Experience:award,Sp:sp,Tp:tp,QuestReplay:questReplay),
                Reject(LocalExperienceItemStatus.PersistenceFailure,"Commit rolled back"),token);
        }
        catch(LocalEntryLeaseException){return Reject(LocalExperienceItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalExperienceItemStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(InvalidDataException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalExperienceItemStatus.Rejected,"Level ticket values exceed native bounds");}
    }
}
