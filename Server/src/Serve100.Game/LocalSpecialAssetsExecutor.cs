using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSpecialAssetsReadCommand : SessionCommand;
public sealed record LocalSpecialAssetsMoveCommand(LocalAssetMove Move) : SessionCommand;
public enum LocalSpecialAssetsStatus { Projected,Moved,Replayed,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalSpecialMoveReplay(LocalAssetMove Request,long Revision,long AccountRevision,LocalAssetMoveResult Result) : IModuleState
{
    public LocalRuneSocketCommand? RuneRequest {get;init;}
    public Guid Owner {get;init;}
    public long Epoch {get;init;}
    public ushort CharacterId {get;init;}
    public string? Scene {get;init;}
}
public sealed record LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalAssetMoveResult? Move=null,bool Apply=false,LocalSpecialMoveReplay? Replay=null,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    internal LocalUniqueAvatarActionState? AvatarReset {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]
        :AvatarReset is null?[Account,Assets,Replay]:[Account,Assets,Replay,AvatarReset];
}
/// <summary>The existing account owner commits complete special profile state with ordinary wallets and inventory.</summary>
public sealed class LocalSpecialAssetsExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalAvatarCloneCatalog? clones=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalSpecialAssetsReadCommand or LocalSpecialAssetsMoveCommand or LocalRuneSocketCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalSpecialAssetsStatus status,string? reason=null)=>new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(status,account,published,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalSpecialAssetsStatus.LeaseLost);
        var townScene=command is LocalSpecialAssetsReadCommand?null:LocalChannelTownScene.CaptureTown(context,account);
        if(!LocalAssetsRules.CanProject(account)&&townScene is null
            &&!(command is LocalSpecialAssetsReadCommand&&LocalSpecialChannelRules.CanProjectAssets(account,context.Snapshot.Get<LocalChannelState>())))
            return Failure(LocalSpecialAssetsStatus.Rejected,"Special assets require a loaded selected character");
        try
        {
            var candidate=published?.BelongsTo(account)==true?published:null;
            var before=await store.ReadAssetsAsync(account,candidate,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            LocalSpecialAssetsRules.Validate(account.Selected!.Gameplay.SpecialAssets);
            if(command is LocalSpecialAssetsReadCommand)
            {
                var repaired=LocalRuneAssetsRules.RepairBagLayout(account.Selected.Gameplay);
                if(ReferenceEquals(repaired,account.Selected.Gameplay))
                    return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Projected,account,before));
                var planned=account.Selected with {Gameplay=repaired};
                var repair=await store.PrepareGameplayChangeAsync(account,before,planned,before,token);
                try{return new("LocalSpecialAssets",Prepared:new Prepared(repair,account,before,planned,null,null,null,null));}
                catch{repair.Dispose();throw;}
            }
            if(LocalChannelTownScene.RequiresScene(context)&&townScene is null
                ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),townScene))
                return Failure(LocalSpecialAssetsStatus.Rejected,"Special moves require a ready town owner");
            var native=command as LocalRuneSocketCommand;
            if(context.Snapshot.Get<LocalSpecialMoveReplay>() is {} replay && replay.Revision==before.Revision && replay.AccountRevision==before.AccountRevision
                &&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch&&replay.CharacterId==account.Selected.Id
                &&replay.Scene==townScene?.TownIdentity
                &&(native is not null?replay.RuneRequest==native:replay.RuneRequest is null&&replay.Request.MatchesRequest(((LocalSpecialAssetsMoveCommand)command).Move)))
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Replayed,account,before,replay.Result,true,replay));
            var request=native is not null?LocalRuneStoneRules.Request(account.Selected.Gameplay,native):((LocalSpecialAssetsMoveCommand)command).Move;
            bool allowPremium=!LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>());
            var clonePlan=clones is null||native is not null?null:LocalAvatarCloneMoveRules.Plan(account,request,clones,allowPremium,townScene);
            var plan=native is not null?LocalRuneStoneRules.Plan(account,account.Selected.Gameplay,request)
                :clonePlan is null?LocalSpecialMoveRules.Plan(account,account.Selected.Gameplay,request,allowPremium)
                :(Next:clonePlan.Character.Gameplay,Result:clonePlan.Result);
            if(LocalSpecialAssetsRules.SameState(account.Selected.Gameplay.SpecialAssets,plan.Next.SpecialAssets))
                return new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Moved,account,before,plan.Result));
            var character=account.Selected with {Gameplay=plan.Next};
            var write=clonePlan is not null?await store.PrepareAvatarCloneMoveAsync(account,before,clonePlan,token)
                :townScene is not null?await store.PrepareTownSceneGameplayChangeAsync(account,before,character,before,townScene,token)
                :await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalSpecialAssets",Prepared:new Prepared(write,account,before,character,request,plan.Result,native,townScene?.TownIdentity,
                context.Snapshot.Get<LocalUniqueAvatarActionState>()));}catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalSpecialAssetsStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalSpecialAssetsStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalSpecialAssetsStatus.Rejected,ex.Message);}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot beforeAccount,LocalAssetsSnapshot before,
            LocalCharacter planned,LocalAssetMove? request,LocalAssetMoveResult? move,LocalRuneSocketCommand? native,string? scene,
            LocalUniqueAvatarActionState? action=null)
        {
            _write=write;var account=write.ProposedAccount;var assets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(beforeAccount,before,planned,assets);
            if(!LocalAssetsRules.MatchesMaterialization(before,before,assets) || !LocalAssetsRules.SameAccountFacts(expected,account)
                || !LocalSpecialAssetsRules.MatchesSpecialMaterialization(planned.Gameplay,account.Selected!.Gameplay))
                throw new InvalidDataException("Prepared special move differs from its complete frozen plan");
            LocalAssetsRules.Validate(assets,account);LocalSpecialAssetsRules.Validate(account.Selected!.Gameplay.SpecialAssets);
            // Publish only with the committed move. Re-equipping the same instance must not restore a ride.
            var reset=action is {Client110Selection:not null,Action:>1}
                &&request is {SourceList:3,SourceSlot:<8} or {DestinationList:3,DestinationSlot:<8}
                ?action with {Action=1,Kind=0,Parts=[]}:null;
            Success=request is null?new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Projected,account,assets,Apply:true))
                :new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Moved,account,assets,move,true,
                    new(request,assets.Revision,assets.AccountRevision,move!)
                        {RuneRequest=native,Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,Scene=scene}){AvatarReset=reset});
            _failure=new("LocalSpecialAssets",new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.PersistenceFailure,beforeAccount,before,Reason:"Commit"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
