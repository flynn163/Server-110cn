using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalAccountStoryStore,ILocalAccountQuestStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountStoryAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAccountStoryPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,accountStory:plan);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountQuestCompletionAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAccountQuestCompletionPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,contractGrant:plan.ContractGrant,accountQuest:plan);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountQuestSyncAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAccountQuestSyncPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,accountQuestSync:plan);
}
