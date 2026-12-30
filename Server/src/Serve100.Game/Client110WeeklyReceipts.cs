using System.Collections.Immutable;

namespace Serve100.Game;

// A display-only view. It is never an inventory, a receipt append proof or an entry entitlement.
public interface IClient110WeeklyReceiptStore
{
    Task<IReadOnlyDictionary<ushort,ImmutableDictionary<string,LocalRewardReceipt>>> ReadWeeklyReceiptsAsync(
        LocalAccountSnapshot account, IReadOnlyList<LocalCharacter> characters, CancellationToken token);
}
