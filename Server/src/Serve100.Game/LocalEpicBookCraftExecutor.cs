using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalEpicBookCraftCommand(ushort Sequence,uint EquipmentId):SessionCommand;
public enum LocalEpicBookCraftStatus { Crafted,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalEpicBookCraftReplay(Guid Owner,long Epoch,string Account,
    ImmutableArray<(LocalEpicBookCraftCommand Request,ushort CharacterId,long Revision,long AccountRevision)> Recent):IModuleState;
public sealed record LocalEpicBookCraftOutcome(LocalEpicBookCraftStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,ushort Error=4,bool Apply=false,LocalEpicBookCraftReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null||Replay is null?[]:[Account,Assets,Replay];
}
public sealed class LocalEpicBookCraftExecutor(ILocalAssetsStore store,ILocalEpicPieceCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEpicBookCraftCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEpicBookCraftStatus status,string? reason=null,ushort error=4)
            =>new("LocalEpicBookCraft",new LocalEpicBookCraftOutcome(status,account,assets,reason,error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEpicBookCraftStatus.LeaseLost);
        try
        {
            // Native sender only permits the ordinary town state (45D09C0 == 1).
            LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            assets=await store.ReadAssetsAsync(account,assets?.BelongsTo(account)==true?assets:null,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets,account);
            var replay=context.Snapshot.Get<LocalEpicBookCraftReplay>();
            if(replay is null||replay.Owner!=account.OwnerGuid||replay.Epoch!=account.Epoch||replay.Account!=account.Account)
                replay=new(account.OwnerGuid,account.Epoch,account.Account,[]);
            var duplicate=replay.Recent.Where(x=>x.Request.Sequence==request.Sequence).ToArray();
            if(duplicate.Length!=0)
            {
                var old=duplicate[0];
                if(old.Request==request&&old.CharacterId==account.Selected!.Id&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                    return new("LocalEpicBookCraft",new LocalEpicBookCraftOutcome(LocalEpicBookCraftStatus.Replay,account,assets));
                return Reject(LocalEpicBookCraftStatus.Rejected,"Stale or conflicting epic book sequence");
            }
            var plan=LocalEpicBookCraftRules.Plan(account,assets,request.EquipmentId,(clock??(()=>DateTimeOffset.UtcNow))(),
                Guid.NewGuid(),(uint)RandomNumberGenerator.GetInt32(1,999999999),catalog);
            var write=await store.PrepareEpicBookMutationAsync(account,assets,LocalEpicBookCraftRules.Proof(plan,catalog),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var after=write.ProposedAssets;
                var recent=replay.Recent.Add((request,next.Selected!.Id,after.Revision,after.AccountRevision));
                if(recent.Length>128)recent=recent.RemoveAt(0);
                var result=new LocalEpicBookCraftOutcome(LocalEpicBookCraftStatus.Crafted,next,after,Apply:true,Replay:replay with {Recent=recent});
                return new("LocalEpicBookCraft",Prepared:new LocalDungeonPreparedEffect(write,new("LocalEpicBookCraft",result),
                    Reject(LocalEpicBookCraftStatus.PersistenceFailure,"Epic book craft commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEpicBookCraftStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEpicBookCraftStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEpicBookCraftStatus.Rejected,ex.Message,
            ex.Message==LocalAssetMutations.DestinationFullReason?(ushort)22:(ushort)4);}
        catch(OverflowException){return Reject(LocalEpicBookCraftStatus.Rejected,"Epic book asset overflow");}
    }
}
