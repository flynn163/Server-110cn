using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidRewardClaimNextCommand:SessionCommand;
// Transient scan progress belongs to the real player's queue and selection.
// It authorizes no reward and never replaces the permanent entitlement/receipt.
public sealed record LocalRaidRewardScanCursor(Guid Owner,long Epoch,ushort Uid,long SelectionGeneration,Guid? AfterRaidId):IModuleState;
public enum LocalRaidRewardClaimStatus {None,Claimed,CapacityBlocked,Stale,RolledBack,Deferred}
public sealed record LocalRaidRewardClaimOutcome(LocalRaidRewardClaimStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets=null,Guid? RaidId=null,byte? Phase=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalRaidRewardScanCursor? Scan {get;init;}
    // Published only by the committed effect. Never reconstruct receipts from bag deltas.
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<(uint Item, uint Count)> SirocoItems {get;init;}=[];
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalRaidRewardClaimStatus.Claimed
        ?Scan is {} claimed?[Account,Assets!,claimed]:[Account,Assets!]
        :Scan is {} observed?[observed]:[];
}

/// <summary>Claims one already durable entitlement in the actual player's
/// existing queue. It neither redraws rewards nor owns a completion VM.</summary>
public sealed class LocalRaidRewardClaimExecutor(ILocalEntryStore entries,ILocalAssetsStore assets,
    ILocalRaidRewardStore rewards,ICommandExecutor inner,ILocalRaidSourceRewardCatalog? catalog=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRaidRewardClaimNextCommand)return await inner.ExecuteAsync(command,context,token);
        var before=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalRaidRewardClaimStatus status,LocalRaidRewardScanCursor? scan=null)
            =>new("LocalRaidRewardClaim",new LocalRaidRewardClaimOutcome(status,before){Scan=scan});
        if(!LocalEntryRules.Owns(before,context.SessionId)||before.Selected is null||before.Phase!=LocalEntryPhase.TownReady
            ||context.Snapshot.Get<LocalChannelState>() is not {Ready:true} channel)return Result(LocalRaidRewardClaimStatus.None);
        try
        {
            if(!await rewards.HasPendingRaidRewardAsync(before,token))
                return Result(LocalRaidRewardClaimStatus.None,new(context.SessionId,before.Epoch,before.Selected.Id,channel.SelectionGeneration,null));
            var account=await entries.ReadLocalEntryAsync(context.SessionId,before.Epoch,token);
            if(account.Account!=before.Account||account.Selected?.Id!=before.Selected.Id||account.Phase!=LocalEntryPhase.TownReady)
                return Result(LocalRaidRewardClaimStatus.Stale);
            account=account with {EmptyRosterProbe=before.EmptyRosterProbe,LastSceneTransition=before.LastSceneTransition};
            var stock=await assets.ReadAssetsAsync(account,token);
            var previous=context.Snapshot.Get<LocalRaidRewardScanCursor>();
            Guid? after=previous is not null&&previous.Owner==context.SessionId&&previous.Epoch==account.Epoch
                &&previous.Uid==account.Selected!.Id&&previous.SelectionGeneration==channel.SelectionGeneration?previous.AfterRaidId:null;
            var entitlements=await rewards.ReadSharedRaidRewardsPageAsync(account,after,token);
            // At most two bounded reads per probe: reach the tail, then wrap.
            // A full blocked page advances for the next probe without a writer.
            if(entitlements.IsDefaultOrEmpty&&after is not null)
                entitlements=await rewards.ReadSharedRaidRewardsPageAsync(account,null,token);
            LocalRaidRewardScanCursor Scan(Guid? cursor)=>new(context.SessionId,account.Epoch,account.Selected!.Id,channel.SelectionGeneration,cursor);
            if(entitlements.IsDefaultOrEmpty)return Result(LocalRaidRewardClaimStatus.None,Scan(null));
            bool blocked=false;
            foreach(var entitlement in entitlements)
                foreach(byte phase in LocalRaidRewardRules.PendingPhases(entitlement))
                {
                    LocalRaidRewardClaim claim;
                    try{claim=LocalRaidRewardRules.Claim(account,stock,entitlement,phase,catalog);}
                    catch(LocalRaidRewardCapacityException){blocked=true;continue;}
                    var write=await rewards.PrepareSharedRaidRewardClaimAsync(claim,token);
                    try
                    {
                        LocalPreparedGameplayProof.Validate(write,account,stock,account.Selected!,claim.Assets);
                        var success=new CommandEffect("LocalRaidRewardClaim",new LocalRaidRewardClaimOutcome(LocalRaidRewardClaimStatus.Claimed,
                            write.ProposedAccount,write.ProposedAssets,entitlement.RaidId,phase){Scan=Scan(entitlement.RaidId),SirocoItems=FinalSirocoItems(entitlement,phase)});
                        return new("LocalRaidRewardClaim",Prepared:new Prepared(success,Result(LocalRaidRewardClaimStatus.RolledBack),write));
                    }
                    catch{write.Dispose();throw;}
                }
            return Result(blocked?LocalRaidRewardClaimStatus.CapacityBlocked:LocalRaidRewardClaimStatus.None,
                Scan(entitlements.Length==64?entitlements[^1].RaidId:null));
        }
        catch(LocalEntryLeaseException){return Result(LocalRaidRewardClaimStatus.Stale);}
    }
    internal static ImmutableArray<(uint Item,uint Count)> FinalSirocoItems(LocalRaidRewardEntitlement entitlement,byte phase)
    {
        if(phase!=1)return [];
        var completion=entitlement.Completions.FirstOrDefault(c=>c.StageIndex==1&&c.RaidType==6
            &&c.Mode is LocalRaidMode.Normal or LocalRaidMode.Hard);
        var result=completion?.Members.FirstOrDefault(m=>m.Member.Uid==entitlement.Uid&&m.Member.Account==entitlement.Account);
        return result is {Eligible:true,DailyRewardAlreadyEarned:false}
            ?result.Reward.Grants.Select(g=>(g.Template.TemplateId,g.Count)).ToImmutableArray():[];
    }

    private sealed class Prepared(CommandEffect success,CommandEffect rollback,IPreparedLocalAssetsWrite write):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return rollback;}}
        public void Dispose()=>write.Dispose();
    }
}
