using System.Data;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Narrow maintenance read: reuse the complete production readers without
    // creating a login, advancing an account epoch or writing gameplay defaults.
    internal async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> ReadMaintenanceSkillStyleAsync(
        string account,ushort characterId,CancellationToken token)
    {
        await _lease.RequireOwnershipAsync(token);
        await using var db=await _factory.OpenAsync(token);
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token);
        var current=await ReadLocalSnapshot(db,tx,token,account);
        var character=current.Characters.SingleOrDefault(c=>c.Id==characterId)
            ??throw new InvalidDataException("Maintenance character does not belong to the reviewed account");
        current=current with {Selected=character};
        var assets=await ReadAssets(db,tx,current,token);
        await tx.CommitAsync(token);
        return(current,assets);
    }
}
