namespace Serve100.Game;

public enum LocalGmOfflineGrantStatus { Granted, Replay, Busy, Rejected, Unconfirmed }

/// <summary>Only a cold SQL receipt read may set ReadBack. Account.Selected is the delivery target,
/// not a persisted login or scene selection, and must never be published to an online session.</summary>
public sealed record LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus Status,
    LocalAccountSnapshot? Account = null, LocalAssetsSnapshot? Assets = null,
    string? Reason = null, bool ReadBack = false)
{
    public int NewCharacterId { get; init; }
    public string? NewCharacterName { get; init; }
}

/// <summary>Operator-authorized delivery through the current game writer. Implementations must
/// serialize with login on the original account row, and return Busy for any online account owner.</summary>
public interface ILocalGmOfflineGrantStore
{
    Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command, CancellationToken token);
    Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command, LocalItemTemplate? template,
        CancellationToken token);
    Task<LocalGmOfflineGrantResult> GrantSpecialMailAsync(LocalGmMailGrantCommand command, LocalGiftSpecialProduct special,
        CancellationToken token)
        => throw new NotSupportedException("Offline rune and talisman direct grants are unavailable");
    Task<LocalGmOfflineGrantResult> ExecuteMaintenanceAsync(LocalGmMaintenanceCommand command, CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected,
            Reason: "Offline GM maintenance is not configured on this store"));
    Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets)?> InspectCharacterAsync(
        string account, ushort character, CancellationToken token)
        => Task.FromResult<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets)?>(null);
    Task<LocalGmOfflineGrantResult> CopyCharacterAsync(string account, ushort sourceCharacter, string newName,
        CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected,
            Reason: "当前存储不支持角色复制"));
}
