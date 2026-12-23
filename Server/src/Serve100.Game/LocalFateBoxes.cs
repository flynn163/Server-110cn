using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Phase boxes and frozen single-candidate exchange boosters share one asset transaction.
public sealed record LocalFateBoxRule(LocalItemTemplate Source,LocalItemTemplate Reward,uint RewardCount,int HideBoosterInfo)
{
    public byte RewardAttachType { get; init; } = 5;
}
public sealed record LocalFateBoxCommand(ushort Sequence,ushort Slot,uint Count,ImmutableArray<byte> CompleteBody) : SessionCommand;
public enum LocalFateBoxStatus { Opened,Replayed,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalFateBoxReplay(Guid Owner,long Epoch,ushort CharacterId,ushort Sequence,string Body,
    string ResourceHash,long Revision,long AccountRevision,LocalFateBoxOutcome Result) : IModuleState;
public sealed record LocalFateBoxOutcome(LocalFateBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    uint SourceTemplate=0,ushort SourceSlot=0,uint Consumed=0,uint RewardTemplate=0,uint RewardCount=0,
    bool Apply=false,string? Reason=null,LocalFateBoxReplay? Replay=null) : IModuleOutcome
{
    public bool RewardCommonInventory { get; init; } = true;
    public byte RewardAttachType { get; init; } = 5;
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}

public static class LocalFateBoxRules
{
    public static bool Body(LocalFateBoxCommand command)=>!command.CompleteBody.IsDefault
        && command.CompleteBody.Length is 6 or 8
        && BinaryPrimitives.ReadUInt16LittleEndian(command.CompleteBody.AsSpan())==command.Slot
        && BinaryPrimitives.ReadUInt32LittleEndian(command.CompleteBody.AsSpan().Slice(2))==command.Count
        && command.CompleteBody.AsSpan().Slice(6).IndexOfAnyExcept((byte)0)<0;

    public static (LocalAssetsSnapshot Next,LocalFateBoxRule Rule,uint Granted) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalFateDefinition definition,LocalFateBoxCommand command)
        =>Plan(account,before,definition.StageBoxes,definition.ResourceHash,definition.ArchivedEventReactivated,command,true);

    internal static (LocalAssetsSnapshot Next,LocalFateBoxRule Rule,uint Granted) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,ImmutableDictionary<uint,LocalFateBoxRule> boxes,string resourceHash,bool archivedEventReactivated,
        LocalFateBoxCommand command,bool commonReward)
    {
        LocalAssetsRules.Validate(before,account);
        if(!Body(command) || command.Count is 0 or >int.MaxValue || !archivedEventReactivated)
            throw new InvalidDataException("Activity box input or reopening policy is unavailable");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==command.Slot)
            ??throw new InvalidDataException("Activity box source is absent");
        if(!LocalItemQuickSlots.OpenInventory(source,before) || !boxes.TryGetValue(source.Template.TemplateId,out var rule)
            || rule.Source!=source.Template
            || !LocalItemRules.ValidTemplate(rule.Source) || rule.Source.Kind!=LocalItemKind.Stackable
            || rule.Source.AccountCommonInventory || rule.Source.FateCollection || !LocalItemRules.OrdinaryNew(source)
            || command.Count>source.Count || account.Selected!.Level<rule.Source.MinimumLevel
            || !LocalItemRules.PermitsJob(rule.Source.UsableJobs,account.Selected.Job)
            || !LocalItemRules.ValidTemplate(rule.Reward) || rule.Reward.AccountCommonInventory!=commonReward
            || rule.Reward.Kind!=LocalItemKind.Stackable || rule.Reward.FateCollection || rule.RewardCount is 0 or >int.MaxValue)
            throw new InvalidDataException("Activity box frozen source, permission or reward is invalid");
        uint total=checked(command.Count*rule.RewardCount);
        // Local conservative quantity policy applies to both common and ordinary
        // rewards until the native getter's high-bit behavior is verified.
        if(total>int.MaxValue)throw new InvalidDataException("Activity box reward exceeds supported quantity");
        // This durable receipt describes this exact consumption of a committed
        // UID/count. Wire sequence is not a permanent business identity.
        string key=$"fate-box:{account.Selected.Id}:{source.InstanceId:N}:{before.Revision}:{source.Count}:{command.Count}";
        string input=JsonSerializer.Serialize(new{ResourceHash=resourceHash,Source=source,Count=command.Count});
        string result=commonReward?JsonSerializer.Serialize(new{Template=rule.Reward,Count=total}):
            JsonSerializer.Serialize(new{Template=rule.Reward,Count=total,rule.RewardAttachType});
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,command.Count,source)],
            [new(rule.Reward,total,new(0,0))],new(),new(key,input,result));
        return(next,rule,total);
    }
}

public sealed class LocalFateBoxExecutor(ILocalAssetsStore store,ILocalFateCatalog catalog,ICommandExecutor inner,
    ILocalFateRewardBoxCatalog? rewardCatalog=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalFateBoxCommand box)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalFateBoxStatus status,string? reason=null)=>new("LocalFateBox",new LocalFateBoxOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalFateBoxStatus.LeaseLost);
        var definition=catalog.Definition;var rewards=rewardCatalog?.Definition;
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
            || !LocalFateBoxRules.Body(box) || definition is null && rewards is null)
            return Failure(LocalFateBoxStatus.Rejected,"Activity box requires a ready town, prepared resources and complete native input");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            string body=Convert.ToBase64String(box.CompleteBody.AsSpan());
            // One bounded immediate retransmission receipt. It expires on any
            // revision, resource, owner or selection change and is never restored.
            if(context.Snapshot.Get<LocalFateBoxReplay>() is {} replay && replay.Owner==account.OwnerGuid && replay.Epoch==account.Epoch
                && replay.CharacterId==account.Selected!.Id && replay.Sequence==box.Sequence
                && replay.ResourceHash==ResourceHash(replay.Result.SourceTemplate) && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision)
                return replay.Body==body
                    ? new("LocalFateBox",replay.Result with {Result=LocalFateBoxStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay})
                    : Failure(LocalFateBoxStatus.Rejected,"Activity box retransmission changes its complete native input");
            var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0 && row.Slot==box.Slot)
                ??throw new InvalidDataException("Activity box source is absent");
            var phaseRule=definition?.StageBoxes.GetValueOrDefault(source.Template.TemplateId);
            bool common=phaseRule is not null && phaseRule.Source==source.Template;
            var plan=common?LocalFateBoxRules.Plan(account,before,definition!,box):rewards is not null
                ?LocalFateRewardBoxRules.Plan(account,before,rewards,box)
                :throw new InvalidDataException("Activity box frozen source is unavailable");
            string hash=common?definition!.ResourceHash:rewards!.ResourceHash;
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan.Next,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,plan.Next);
                var outcome=new LocalFateBoxOutcome(LocalFateBoxStatus.Opened,write.ProposedAccount,write.ProposedAssets,
                    plan.Rule.Source.TemplateId,box.Slot,box.Count,plan.Rule.Reward.TemplateId,plan.Granted,true)
                    {RewardCommonInventory=common,RewardAttachType=plan.Rule.RewardAttachType};
                var nextReplay=new LocalFateBoxReplay(account.OwnerGuid,account.Epoch,account.Selected!.Id,box.Sequence,body,
                    hash,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,outcome);
                return new("LocalFateBox",Prepared:new LocalDungeonPreparedEffect(write,new("LocalFateBox",outcome with {Replay=nextReplay}),
                    Failure(LocalFateBoxStatus.PersistenceFailure,"Activity box COMMIT rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalFateBoxStatus.LeaseLost,"Activity box owner or complete durable facts changed");}
        catch(LocalEntryPersistenceException error){return Failure(LocalFateBoxStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Failure(LocalFateBoxStatus.Rejected,error.Message);}
        catch(OverflowException){return Failure(LocalFateBoxStatus.Rejected,"Activity box quantity overflows supported range");}

        string? ResourceHash(uint source)
        {
            if(definition?.StageBoxes.ContainsKey(source)==true)return definition.ResourceHash;
            if(rewards is null)return null;
            LocalFateRewardBoxRules.ValidateDefinition(rewards);
            return rewards.Boxes.ContainsKey(source)?rewards.ResourceHash:null;
        }
    }
}
