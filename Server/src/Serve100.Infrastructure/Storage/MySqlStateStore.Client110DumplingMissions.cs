using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:IClient110DumplingMissionStore
{
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareMissionClaimAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,Client110DumplingMissionPlan plan,CancellationToken token)
    {
        if(!DumplingHouseEnabled||expected.Selected is null||plan.Replay)throw new LocalEntryLeaseException();
        MySqlWriteTransaction? write=null;IPreparedLocalAssetsWrite? prepared=null;bool coreStarted=false;
        try
        {
            write=await _lease.BeginWriteAsync(token,IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write,expected.Account,token);
            await LockAssetCharactersAsync(write,expected.Selected.Id,null,token);
            string key=DumplingKey(expected.Account);
            var actual=await ReadReturnValueAsync<Client110DumplingHouseState>(write.Connection,write.Transaction,key,token)??new();
            if(!Client110DumplingHouseMissions.Same(actual,plan.Previous))throw new LocalEntryLeaseException();
            Client110DumplingHouseMissions.ValidateClaimTransition(plan);
            if(plan.Index<0||plan.Index>=27||plan.Next.MissionClaimSequence!=checked(actual.MissionClaimSequence+1)
                ||!plan.Next.MissionClaimed.Contains(plan.Index))throw new InvalidDataException("Invalid restaurant claim transition");
            coreStarted=true;
            prepared=await PrepareGameplayChangeCore(expected,before,plan.Character,plan.Assets,null,token,
                sharedWrite:write,deathScope:DeathReadScope.Full);
            await SaveReturnValueAsync(write,key,plan.Next,token);
            return prepared;
        }
        catch(Exception error)
        {
            if(prepared is not null)prepared.Dispose();else if(write is not null&&!coreStarted)DisposeFailedLocalWrite(write,error);
            if(error is MySqlException sql)throw new LocalEntryPersistenceException("DumplingMissionPrepare",sql);
            throw;
        }
    }
}
