using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalCargoStageGiftCatalog
{
    LocalItemTemplate? Source { get; }
    LocalItemTemplate? GetSource(uint templateId) => Source?.TemplateId == templateId ? Source : null;
}
public sealed record LocalCargoStageGiftPlan(LocalCashPackageOpenCommand Request,long UsedAt,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalCargoStageGiftCatalog Catalog,
    LocalChannelTownScene? TownScene=null);
public static class LocalCargoStageGiftRules
{
    public const uint SourceId=490709682;
    public const uint ServiceId=490709687;
    public const uint Client110SourceId=490714205;
    public const uint Client110ServiceId=490705297;
    public const uint RefinedSilverSourceId=490033776;
    public const uint RefinedSilverServiceId=10334926;
    private static ushort Capacity(uint source)=>source switch
    {
        SourceId or Client110SourceId=>104,
        RefinedSilverSourceId=>56,
        _=>0
    };
    public static bool IsSupportedSource(uint templateId)=>Capacity(templateId)!=0;
    public static LocalCargoStageGiftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCashPackageOpenCommand request,ILocalCargoStageGiftCatalog catalog,long now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected??throw new InvalidDataException("Cargo stage gift requires a selected character");
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene)||now<=0||request.RequestOpcode!=160||!request.RandomRequest
            ||request.Category!=0||request.Subcategory!=0||request.Selections.IsDefault||!request.Selections.IsEmpty
            ||request.Candidates.IsDefault||!request.Candidates.IsEmpty)
            throw new InvalidDataException("Cargo stage gift requires its exact single booster request");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot)
            ??throw new InvalidDataException("Cargo stage gift source absent");
        var template=catalog.GetSource(source.Template.TemplateId)
            ??throw new InvalidDataException("Cargo stage gift resource unavailable");
        ushort target=Capacity(template.TemplateId);
        if(target==0||template.TemplateId!=source.Template.TemplateId)
            throw new InvalidDataException("Cargo stage gift requires its exact single booster request");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.Attributes.Locked
            ||!LocalItemRules.OrdinaryNew(source)||source.Count==0||!LocalItemRules.Position(source,before)
            ||!LocalItemQuickSlots.OpenInventory(source,before)
            ||LocalFixedExpirationPolicy.IsExpired(source,now)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} deadline&&deadline<=now
            ||character.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,character.Job)
            ||before.PersonalCargoCapacity<8||before.PersonalCargoCapacity>=target||(before.PersonalCargoCapacity-8)%16!=0)
            throw new InvalidDataException("Cargo stage gift identity, expiry or native stage is unavailable");
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source))
            with {PersonalCargoCapacity=target};
        LocalAssetsRules.Validate(next,account);
        return new(request,now,character,next,catalog,townScene);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCargoStageGiftPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.TownScene);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Cargo stage gift changes unrelated state");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,
            plan.Assets with {PersonalCargoCapacity=before.PersonalCargoCapacity},townScene:plan.TownScene);
    }
}
public sealed class LocalCargoStageGiftExecutor(ILocalAssetsStore store,ILocalCargoStageGiftCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalCashPackageOpenCommand open)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        string request=JsonSerializer.Serialize(open);
        string scene=$"cargo-stage:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected?.Id}";
        var replay=context.Snapshot.Get<LocalCommerceReplay>();
        bool repeating=replay is not null&&replay.Request==request&&replay.Scene==scene&&replay.Result.CargoStageGiftApplied;
        var matchedSource=assets is null?null:LocalItemRules.All(assets).FirstOrDefault(x=>x.Location==0&&x.Slot==open.Slot&&LocalCargoStageGiftRules.IsSupportedSource(x.Template.TemplateId));
        if(!repeating&&matchedSource is null)
            return await inner.ExecuteAsync(command,context,token);
        CommandEffect Reject(LocalCommerceStatus status,string? reason=null)=>new("LocalCommerce",new LocalCommerceOutcome(status,account,assets,Reason:reason,Error:4));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalCommerceStatus.LeaseLost);
        try
        {
            var townScene=LocalNativeItemSceneRules.RequireOrdinaryTownOrClient110Lobby(context,account,towns);
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(repeating&&replay!.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return new("LocalCommerce",replay.Result with {Account=account,Assets=assets,Apply=false,Replay=null});
            var plan=LocalCargoStageGiftRules.Plan(account,assets,open,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),townScene);
            uint openedTemplateId=LocalItemRules.All(assets).Single(x=>x.Location==0&&x.Slot==open.Slot).Template.TemplateId;
            var write=await store.PrepareCargoStageGiftAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var result=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,write.ProposedAccount,write.ProposedAssets,Grants:[],Apply:true)
                    {OpenedBoxTemplate=openedTemplateId,CargoStageGiftApplied=true,RefreshPersonalCargo=true};
                result=result with {Replay=new(request,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,result){Scene=scene}};
                return new("LocalCommerce",Prepared:new LocalDungeonPreparedEffect(write,new("LocalCommerce",result),Reject(LocalCommerceStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalCommerceStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalCommerceStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalCommerceStatus.Rejected,ex.Message);}
    }
}
