namespace Serve100.Game;

public enum LocalMidsummer2021Status {Drawn,Claimed,Replay,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalMidsummer2021Replay(LocalMidsummer2021Command Request,Guid Owner,long Epoch,ushort Character,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalMidsummer2021Outcome(LocalMidsummer2021Status Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,int ResultIndex=-1,bool Apply=false,string? Reason=null,LocalMidsummer2021Replay? Replay=null):IModuleOutcome
{
    public bool MailDelivered {get;init;}
    public string Status=>Result.ToString();
    public System.Collections.Immutable.ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}

// A dedicated branch of the existing commerce executor. It owns no socket,
// account cache or write transaction; the session remains the serial owner.
public sealed class LocalMidsummer2021Executor(ILocalAssetsStore store,ILocalMidsummer2021Catalog? catalog,
    Func<DateTimeOffset>? clock=null,Func<uint,uint>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var request=(LocalMidsummer2021Command)command;
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalMidsummer2021Status result,string? reason=null)=>new("LocalMidsummer2021",new LocalMidsummer2021Outcome(result,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalMidsummer2021Status.LeaseLost);
        try
        {
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account)
                ||context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus)
                throw new InvalidDataException("Midsummer requires the current ordinary town commerce owner");
            if(catalog is null||store is not ILocalMidsummer2021Store summerStore)
                throw new InvalidDataException("Midsummer resource or atomic store is unavailable");
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(catalog.Get().IsClient110Stage2023 && LocalMidsummer2021Rules.TryReadStage2023Replay(assets,account,request,out int previous))
                return new("LocalMidsummer2021",new LocalMidsummer2021Outcome(LocalMidsummer2021Status.Replay,account,assets,previous));
            if(context.Snapshot.Get<LocalMidsummer2021Replay>() is {} replay&&replay.Request==request
                &&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.Character==account.Selected!.Id
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return new("LocalMidsummer2021",new LocalMidsummer2021Outcome(LocalMidsummer2021Status.Replay,account,assets));
            var plan=LocalMidsummer2021Rules.Plan(account,assets,request,catalog,(clock?.Invoke()??DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),random);
            var write=await summerStore.PrepareMidsummer2021Async(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAssets;var nextAccount=write.ProposedAccount;
                var success=new LocalMidsummer2021Outcome(request.Action==0?LocalMidsummer2021Status.Drawn:LocalMidsummer2021Status.Claimed,
                    nextAccount,next,plan.ResultIndex,true,Replay:new(request,nextAccount.OwnerGuid,nextAccount.Epoch,nextAccount.Selected!.Id,next.Revision,next.AccountRevision))
                {
                    MailDelivered=plan.MailDelivered
                };
                return new("LocalMidsummer2021",Prepared:new LocalDungeonPreparedEffect(write,new("LocalMidsummer2021",success),
                    Reject(LocalMidsummer2021Status.PersistenceFailure,"Midsummer commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalMidsummer2021Status.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Reject(LocalMidsummer2021Status.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Reject(LocalMidsummer2021Status.Rejected,error.Message);}
        catch(OverflowException){return Reject(LocalMidsummer2021Status.Rejected,"Midsummer asset or account state exceeds its native bounds");}
    }
}
