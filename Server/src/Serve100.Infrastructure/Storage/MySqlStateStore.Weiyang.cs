using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,townScene:scene);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangSortAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,SessionCommand command,LocalChannelTownScene? scene,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,expected.Selected!,next,null,token,townScene:scene,
            inventoryAction:LocalInventoryAction.Sort,
            weiyangProof:(account,actual)=>LocalWeiyangMoveRules.ValidateSort(account,actual,next,command));

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangMoveAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangMovePlan plan,CancellationToken token)
    {
        if(plan.Scene is null)throw new InvalidDataException("Channel inventory move omitted its frozen native scene");
        plan.Scene.Require(expected);
        return PrepareGameplayChangeCore(expected,before,expected.Selected!,plan.Assets,null,token,weiyangMove:plan);
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangDisjointAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangDisjointPlan plan,LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assetCatalog,
        ILocalItemTemplates materialTemplates,ILocalCommerceCatalog commerce,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,
            weiyangProof:(account,actual)=>LocalWeiyangDisjointRules.Validate(account,actual,plan,planner,assetCatalog,materialTemplates,commerce));

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangAdmissionPlan plan,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,
        ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,
            weiyangProof:(account,actual)=>LocalWeiyangEntryRules.Validate(account,actual,plan,dungeons,runtime,odd,templates));

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangOddAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangOddMutationPlan plan,LocalWeiyangOddPlanner planner,ILocalWeiyangAssetCatalog assetCatalog,
        ILocalItemTemplates materialTemplates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,
            weiyangProof:(account,actual)=>LocalWeiyangOddMutationRules.Validate(account,actual,plan,planner,assetCatalog,materialTemplates));

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangPickupAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,LocalWeiyangPickupProof proof,LocalWeiyangGroundRules rules,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,
            weiyangProof:(account,actual)=>rules.ValidatePickup(account,actual,character,next,proof));

    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangCompassBoxAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangCompassBoxPlan plan,ILocalWeiyangCompassBoxCatalog boxes,ILocalWeiyangDungeonCatalog dungeons,
        ILocalWeiyangAssetCatalog templates,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,
            weiyangProof:(account,actual)=>LocalWeiyangCompassBoxRules.Validate(account,actual,plan,boxes,dungeons,templates));
    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangCompassCraftAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeiyangCompassCraftPlan plan,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,
            weiyangProof:(current,actual)=>LocalWeiyangCompassCraftRules.Validate(current,actual,plan,dungeons,odd,templates));
}
