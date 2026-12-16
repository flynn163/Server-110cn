using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventurePurchaseCommand(bool Capsule,byte Category,uint Item,uint Count,ushort Sequence,
    long? Position=null,bool? IsNew=null):SessionCommand;
public sealed record LocalAdventurePurchaseReplay(Guid Owner,long Epoch,ushort Character,LocalAdventurePurchaseCommand Request):IModuleState;
public sealed record LocalAdventurePurchasePlan(LocalAdventurePurchaseCommand Request,DateTimeOffset At,LocalAdventureState State,
    LocalCharacter Character,LocalAssetsSnapshot Assets);
public sealed record LocalAdventurePurchaseOutcome(ushort Error,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalAdventurePurchaseReplay? Replay=null,bool Publish=false):IModuleOutcome
{
    public ImmutableArray<LocalAssetGrantResult> Grants {get;init;}=[];
    public string Status=>Error==0?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Publish&&Replay is not null&&Assets is not null?[Account,Assets,Replay]:[];
}
public interface ILocalAdventurePurchaseStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAdventurePurchaseAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAdventurePurchasePlan plan,LocalAdventurePurchaseRules rules,CancellationToken token);
}
public sealed class LocalAdventurePurchaseRules(ILocalItemTemplates items,ILocalProgressionCatalog progression,ILocalSkillCatalog skills)
{
    public LocalAdventurePurchasePlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAdventurePurchaseCommand request,
        DateTimeOffset at,out ushort error)
    {
        error=3;
        if(account.Selected is not {} character||account.AdventureEconomy is not {} catalog)return null;
        LocalAssetsRules.Validate(before,account);
        var state=catalog.ForMonth(account.Adventure,at);
        if(request.Capsule)
        {
            if(character.Level<catalog.MinimumCharacterLevel){error=14;return null;}
            if(character.Level>catalog.MaximumCharacterLevel){error=13;return null;}
            uint gain=catalog.CapsulePreview(state.CapsuleCharge);
            if(gain==0)return null;
            var growth=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,character.Gameplay.Progression,gain,progression);
            var profile=LocalSkillBuilds.ApplyProgression(character.Gameplay,growth.Progression);
            if(growth.Level!=character.Level)
                profile=LocalSkillsRules.Advance(character.Job,growth.Level,profile,growth.Progression.GrowType,skills);
            error=0;
            return new(request,at,state with {CapsuleCharge=state.CapsuleCharge-catalog.ChargeConsumed(state.CapsuleCharge)},
                character with {Level=growth.Level,Stats=growth.Stats,Gameplay=profile},before);
        }
        if(request.Count==0||!catalog.Offers.TryGetValue((request.Category,request.Item),out var offer)
            ||items.Get(request.Item) is not {} template)return null;
        if(state.Level<offer.MinimumLevel){error=235;return null;}
        uint bought=state.Purchases.GetValueOrDefault(request.Item);
        if((ulong)bought+request.Count>offer.MonthlyLimit){error=19;return null;}
        ulong debit=(ulong)offer.Price*request.Count;
        uint balance=request.Category switch {0=>state.Points0,1=>state.Points1,2=>state.Points2,3=>state.Points3,_=>0};
        if(debit>balance){error=22;return null;}
        var assets=before;
        if(catalog.AccountRubies.Contains(request.Item))
        {
            ulong quantity=(ulong)state.Arad.Items.GetValueOrDefault(request.Item)+request.Count;
            if(quantity>int.MaxValue){error=19;return null;}
            state=state with {Arad=state.Arad with {Items=state.Arad.Items.SetItem(request.Item,(uint)quantity)}};
        }
        else
        {
            var grant=LocalGiftBoxRules.Grant(template,request.Count,at);
            try {assets=LocalAssetMutations.PlanPurchase(account,before,[],[grant],new());}
            catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason){error=204;return null;}
        }
        uint remaining=balance-(uint)debit;
        state=request.Category switch {0=>state with {Points0=remaining},1=>state with {Points1=remaining},
            2=>state with {Points2=remaining},3=>state with {Points3=remaining},_=>throw new InvalidDataException("Unsupported adventure currency")};
        error=0;
        return new(request,at,state with {Purchases=state.Purchases.SetItem(request.Item,bought+request.Count)},character,assets);
    }

    public void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAdventurePurchasePlan plan)
    {
        var rebuilt=Plan(account,before,plan.Request,plan.At,out _);
        if(rebuilt is null||!rebuilt.State.Same(plan.State)||!LocalAssetsRules.SameAccountFacts(
            account with {Selected=rebuilt.Character},account with {Selected=plan.Character})||!LocalItemRules.SameAssets(rebuilt.Assets,plan.Assets))
            throw new InvalidDataException("Adventure purchase changed the authorized growth, balance or inventory");
    }
}
public sealed class LocalAdventurePurchaseExecutor(ILocalAssetsStore assets,ILocalAdventurePurchaseStore store,
    LocalAdventurePurchaseRules rules,ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAdventurePurchaseCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(ushort error)=>new("LocalAdventurePurchase",new LocalAdventurePurchaseOutcome(error,account,null));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character)return Result(3);
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(!LocalAssetsRules.CanMove(account,run,context.Snapshot.Get<LocalTownRecovery>())||run?.Current(account)==true&&run.Phase!=LocalDungeonPhase.Idle)
            return Result(request.Capsule?(ushort)19:(ushort)3);
        if(context.Snapshot.Get<LocalAdventurePurchaseReplay>() is {} last&&last.Owner==context.SessionId&&last.Epoch==account.Epoch
            &&last.Character==character.Id&&(last.Request with {IsNew=request.IsNew})==request)
            return new("LocalAdventurePurchase",new LocalAdventurePurchaseOutcome(0,account,context.Snapshot.Get<LocalAssetsSnapshot>(),last));
        if(request.IsNew==false)return Result(3);
        try
        {
            var before=await assets.ReadAssetsAsync(account,token);
            var plan=rules.Plan(account,before,request,(time??TimeProvider.System).GetUtcNow(),out ushort error);
            if(plan is null)return Result(error);
            var write=await store.PrepareAdventurePurchaseAsync(account,before,plan,rules,token);
            try
            {
                var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,write.ProposedAssets) with {Adventure=plan.State};
                if(!expected.Adventure.Same(write.ProposedAccount.Adventure)||!LocalAssetsRules.SameAccountFacts(expected,write.ProposedAccount)||!LocalAssetsRules.MatchesMaterialization(before,plan.Assets,write.ProposedAssets))
                    throw new InvalidDataException("Adventure purchase returned unrelated account or asset changes");
                var replay=new LocalAdventurePurchaseReplay(context.SessionId,account.Epoch,character.Id,request);
                var success=new CommandEffect("LocalAdventurePurchase",new LocalAdventurePurchaseOutcome(0,write.ProposedAccount,write.ProposedAssets,replay,true)
                    {Grants=LocalAssetMutations.Granted(before,write.ProposedAssets)});
                return new("LocalAdventurePurchase",Prepared:new LocalDungeonPreparedEffect(write,success,Result(3)));
            }
            catch {write.Dispose();throw;}
        }
        catch(InvalidDataException){return Result(3);}
        catch(LocalEntryPersistenceException){return Result(3);}
    }
}
