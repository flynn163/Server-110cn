using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Both projections use the current transaction. On a selected-character read,
    // the asset rows also supply the character's worn equipment.
    private async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, ReceiptJson? Receipts)>
        ReadGameplaySnapshot(MySqlConnection db, MySqlTransaction transaction, LocalAccountSnapshot expected,
            bool validateGlobalAssets, CancellationToken token, ReceiptJson? expectedReceipts = null,
            bool fenceBeforeAssets = false, bool selectedCharacterOnly = false,
            ScopedAssetRead pickupScope = default, LocalAssetsSnapshot? pickupAssets = null,
            DeathReadScope deathScope = DeathReadScope.Full, bool pickupCheckpointChanged = false, bool loginRead = false)
    {
        if (selectedCharacterOnly && validateGlobalAssets)
            throw new InvalidOperationException("Global validation requires the complete account roster.");
        if (pickupScope.IsScoped && (!selectedCharacterOnly || pickupAssets is null || validateGlobalAssets))
            throw new InvalidOperationException("Scoped pickup requires the selected owner's asset projection.");
        if (deathScope != DeathReadScope.Full && (!selectedCharacterOnly || pickupAssets is null || validateGlobalAssets || pickupScope.IsScoped))
            throw new InvalidOperationException("Scoped death requires the selected owner's unchanged inventory.");
        long characterId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
        var ownerReceipts=pickupAssets?.ReceiptStoreSnapshot is ReceiptJson ownerMemo
            &&ReferenceEquals(ownerMemo.Values,pickupAssets.Receipts)?ownerMemo:null;
        // A cold inspection may have replaced the weak slot of an oversized history.
        // The committed owner still holds the original immutable root across roster switches.
        // This is only a candidate: the same database generation / suffix proof is mandatory.
        var receiptCandidate = expectedReceipts ?? ownerReceipts ?? _receiptJson.Get(characterId)
            ?? (_fastRuntimePath ? GetCommittedSnapshot(expected.Account, (ushort)characterId)?.Receipts : null);
        if (receiptCandidate is not null && receiptCandidate.CharacterId != characterId)
            throw new InvalidDataException("Receipt append expectation belongs to a different character.");
        bool batchReceipts = receiptCandidate is not null;
        ReceiptJson? verifiedReceipts = null;
        LocalAccountSnapshot account;
        LocalAssetsSnapshot assets;
        bool fallbackToFull = false;
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.Parameters.AddWithValue("@account", expected.Account);
            command.Parameters.AddWithValue("@id", characterId);
            IReadOnlyDictionary<string, LocalGameplayProfile> profiles = ImmutableDictionary<string, LocalGameplayProfile>.Empty;
            bool pickupUsesDigest = false;
            string mainSql = deathScope != DeathReadScope.Full
                ? DeathProjectionSql
                : pickupScope.IsScoped
                    ? BuildPickupProjectionSql(command, expected, pickupScope, pickupCheckpointChanged, out pickupUsesDigest)
                    : (selectedCharacterOnly ? SelectedSnapshotProjectionSql : SnapshotProjectionSql) +
                      (validateGlobalAssets ? ";\n" + GlobalIdentityQuery(command,out profiles,ScopedAssetIdentitySql) : "") + ";\n" + AssetProjectionSql;
            command.CommandText = mainSql + (batchReceipts ? ";\n" + ReceiptDigestProjectionSql : "");
            if(selectedCharacterOnly && !pickupScope.IsScoped)
                command.CommandText=OfferMailbox(command,command.CommandText,expected.Selected);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (deathScope != DeathReadScope.Full)
                (account,assets)=await ReadDeathProjectionResults(reader,expected,pickupAssets!,token);
            else if (pickupScope.IsScoped)
            {
                (account, assets, fallbackToFull) = await ReadPickupProjectionResults(reader, expected, pickupAssets!, pickupScope,
                    pickupCheckpointChanged, pickupUsesDigest, fenceBeforeAssets, token);
            }
            else
            {
                account = await ReadLocalSnapshotResults(reader, expected.Account, validateGlobalAssets, profiles, token,
                    selectedCharacterOnly ? expected.Selected!.Id : null,selectedCharacterOnly?expected.Selected!.Gameplay.Mailbox:null);
                if (account.Selected is not { } selected || selected.Id != expected.Selected?.Id)
                    throw new LocalEntryLeaseException();
                if (fenceBeforeAssets)
                {
                    if (selectedCharacterOnly) FenceAssetVersions(account, expected);
                    else FenceAssets(account, expected);
                }
                if (!await reader.NextResultAsync(token))
                    throw new InvalidDataException("Gameplay asset projection is absent.");
                (assets, selected) = await ReadAssetProjectionResults(reader, account, token, populateWorn: selectedCharacterOnly);
                if (selectedCharacterOnly)
                {
                    if (fenceBeforeAssets && selected.Weapon != expected.Selected!.Weapon)
                        throw new LocalEntryLeaseException();
                    account = account with { Selected = selected, Characters = expected.Characters
                        .Select(row => row.Id == selected.Id ? selected : row).ToImmutableArray() };
                }
            }
            if (!fallbackToFull)
            {
                if (batchReceipts)
                {
                    if (!await reader.NextResultAsync(token))
                        throw new InvalidDataException("Gameplay receipt projection is absent.");
                    if (await ReceiptDocumentResultsMatchAsync(reader, receiptCandidate!, token))
                        verifiedReceipts = receiptCandidate;
                    else if (expectedReceipts is not null)
                        throw new InvalidDataException("Stored receipt bytes differ from the authorized append.");
                }
                if (await reader.NextResultAsync(token))
                    throw new InvalidDataException("Gameplay snapshot contains an unexpected result.");
            }
        }
        if (fallbackToFull)
            return await ReadGameplaySnapshot(db, transaction, expected, validateGlobalAssets, token, expectedReceipts,
                fenceBeforeAssets, selectedCharacterOnly, ScopedAssetRead.Full, pickupAssets, deathScope,
                pickupCheckpointChanged: false);
        if (verifiedReceipts is not null && expectedReceipts is not null)
            _receiptJson.Put(verifiedReceipts);
        // The database-maintained generation binds the previously verified
        // immutable history. A miss may validate its unchanged prefix and read
        // only the suffix; explicit maintenance cold audits remain separate.
        var receipts = verifiedReceipts is { } memo
            ? (Values: memo.Values, Memo: (ReceiptJson?)memo)
            : await ReadReceiptJsonAsync(db, transaction, characterId, token, expectedReceipts, candidate: receiptCandidate, loginRead: loginRead);
        assets=assets with {Receipts=receipts.Values,ReceiptStoreSnapshot=receipts.Memo};
        return (account, deathScope!=DeathReadScope.Full?assets:BindPickupCarrySnapshot(account,assets,pickupScope),receipts.Memo);
    }

    private static bool SameGameplayAccountFacts(LocalAccountSnapshot actual, LocalAccountSnapshot expected,
        bool selectedCharacterOnly)
        => selectedCharacterOnly
            ? LocalAssetsRules.SameAccountFacts(actual with { Characters = [actual.Selected!] },
                expected with { Characters = [expected.Selected!] })
            : LocalAssetsRules.SameAccountFacts(actual, expected);
}
