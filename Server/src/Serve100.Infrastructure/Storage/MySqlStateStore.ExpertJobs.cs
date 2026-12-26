using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareExpertJobAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalExpertJobPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,townScene:plan.TownScene,expertJob:plan);
}
