using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRandomBoxDefinition(LocalItemTemplate Source,LocalItemTemplate Key,LocalItemTemplate Reward,ushort UsableEvent);
public interface ILocalRandomBoxCatalog { LocalRandomBoxDefinition? FindRandomBox(uint template); }
public sealed record LocalRandomBoxOpenCommand(ushort Sequence,ushort SourceSlot,uint SourceTemplateId,ushort KeySlot,uint KeyTemplateId,ushort Count):SessionCommand;
public enum LocalRandomBoxStatus { Opened,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalRandomBoxReplay(Guid Owner,long Epoch,int Character,LocalRandomBoxOpenCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalRandomBoxOutcome(LocalRandomBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalItemAsset> Rewards=default,string? Reason=null,LocalRandomBoxReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalRandomBoxStatus.Opened&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

public static class LocalRandomBoxRules
{
    public static LocalGiftBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRandomBoxOpenCommand request,
        ILocalRandomBoxCatalog catalog,ImmutableArray<ushort> activities,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account,townScene);
        var definition=catalog.FindRandomBox(request.SourceTemplateId)??throw new InvalidDataException("Complete keyed random-box resources are unavailable");
        if(activities.IsDefault||!activities.Contains(definition.UsableEvent))
            throw new InvalidDataException("The PVF random-box activity is inactive; source and key remain unchanged");
        if(request.Count is <1 or >100||request.SourceSlot==request.KeySlot||request.KeyTemplateId!=definition.Key.TemplateId
            ||definition.Source.TemplateId!=request.SourceTemplateId||definition.Source.TemplateId==definition.Key.TemplateId
            ||definition.Reward.TemplateId==definition.Source.TemplateId||definition.Reward.TemplateId==definition.Key.TemplateId
            ||definition.Source.Kind!=LocalItemKind.Stackable||definition.Key.Kind!=LocalItemKind.Stackable||definition.Reward.Kind!=LocalItemKind.Stackable)
            throw new InvalidDataException("Random-box identity, count or complete reward is invalid");
        var source=Require(request.SourceSlot,definition.Source);var key=Require(request.KeySlot,definition.Key);
        var grant=LocalGiftBoxRules.Grant(definition.Reward,request.Count,now);
        var debits=ImmutableArray.Create(new LocalAssetDebit(source.InstanceId,request.Count,source),new LocalAssetDebit(key.InstanceId,request.Count,key));
        var next=LocalAssetMutations.PlanChange(account,before,debits,[grant],new(),debitTime:now);
        return new(account.Selected!,next,[new(definition.Reward.TemplateId,request.Count,definition.Reward)]){Debits=debits};

        LocalItemAsset Require(ushort slot,LocalItemTemplate template)
        {
            var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==slot)
                ??throw new InvalidDataException("Random-box source or key slot is empty");
            var character=account.Selected!;
            if(!LocalItemRules.SameBoxSourceTemplate(row.Template,template)||row.Count<request.Count
                ||!LocalItemRules.OrdinaryUsable(row)||row.Attributes.Locked
                ||LocalFixedExpirationPolicy.IsExpired(row,now.ToUnixTimeSeconds())
                ||!LocalItemQuickSlots.OpenInventory(row,before)
                ||character.Level<template.MinimumLevel
                ||!(character.Job<16?(template.UsableJobs&(1<<character.Job))!=0:character.Job==16&&template.UsableJobs==ushort.MaxValue))
                throw new InvalidDataException("Random-box source or key quantity, instance or character qualification is unavailable");
            return row;
        }
    }
}

public sealed class LocalRandomBoxExecutor(ILocalAssetsStore store,ILocalRandomBoxCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,ImmutableArray<ushort> activities=default):ICommandExecutor
{
    private readonly ImmutableArray<ushort> _activities=activities.IsDefault?LocalServerActivities.Current:activities;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRandomBoxOpenCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalRandomBoxStatus status,string? reason=null)=>new("LocalRandomBox",new LocalRandomBoxOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalRandomBoxStatus.LeaseLost);
        var townScene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
            ||context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account)
            ||context.Snapshot.Get<LocalDungeonState>() is {} run&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return Reject(LocalRandomBoxStatus.Rejected,"Random-box opening requires the ordinary town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalRandomBoxReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.Request==request&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalRandomBoxStatus.Replay);
            var plan=LocalRandomBoxRules.Plan(account,assets,request,catalog,_activities,(clock??(()=>DateTimeOffset.UtcNow))(),townScene);
            var write=townScene is null
                ?await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,assets,plan.Character,plan.Assets,townScene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                uint rewardId=plan.Rewards.Single().TemplateId;
                // A merged stack's entire balance is not the acquired quantity shown by ACK1122.
                // Keep the actual persisted core/slot/UID, but display only this transaction's delta.
                var rewards=LocalItemRules.All(rows).Where(x=>x.Template.TemplateId==rewardId)
                    .Select(x=>(Row:x,Prior:LocalItemRules.All(assets).SingleOrDefault(y=>y.InstanceId==x.InstanceId)?.Count??0))
                    .Where(x=>x.Row.Count>x.Prior).Select(x=>x.Row with {Count=x.Row.Count-x.Prior}).ToImmutableArray();
                if(rewards.IsDefaultOrEmpty||rewards.Length>100||rewards.Aggregate(0u,(sum,x)=>checked(sum+x.Count))!=request.Count
                    ||rewards.Any(x=>x.Location!=0||x.Template.Kind!=LocalItemKind.Stackable))
                    throw new InvalidDataException("Random-box commit did not preserve the complete fixed reward");
                var success=new CommandEffect("LocalRandomBox",new LocalRandomBoxOutcome(LocalRandomBoxStatus.Opened,next,rows,rewards,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision)));
                return new("LocalRandomBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalRandomBoxStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalRandomBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalRandomBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalRandomBoxStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalRandomBoxStatus.Rejected,"Random-box quantity overflow");}
    }
}
