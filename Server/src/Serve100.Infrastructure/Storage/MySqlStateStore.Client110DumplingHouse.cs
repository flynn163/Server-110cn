using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110DumplingHouseStore
{
    internal bool DumplingHouseEnabled { get; set; }
    private static string DumplingKey(string account) => "client110-dumpling-house:v1:" + account;

    async ValueTask<Client110DumplingHouseState> IClient110DumplingHouseStore.ReadAsync(LocalAccountSnapshot account, CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadReturnValueAsync<Client110DumplingHouseState>(db, null, DumplingKey(account.Account), token)
            ?? new Client110DumplingHouseState();
    }

    ValueTask<Client110DumplingHouseState> IClient110DumplingHouseStore.UpdateAsync(LocalAccountSnapshot account,
        Func<Client110DumplingHouseState, Client110DumplingHouseState> update, CancellationToken token)
        => UpdateDumplingHouseAsync(account, update, null, token);

    async ValueTask IClient110DumplingHouseStore.CreditCompletionAsync(LocalAccountSnapshot account, string completion, int count, CancellationToken token)
    {
        if (!DumplingHouseEnabled) return;
        if (count is not (15 or 40 or 60) || string.IsNullOrWhiteSpace(completion) || completion.Length > 120)
            throw new InvalidDataException("Invalid restaurant completion");
        await UpdateDumplingHouseAsync(account, state => state.Refill(count), completion, token);
    }

    private async ValueTask<Client110DumplingHouseState> UpdateDumplingHouseAsync(LocalAccountSnapshot account,
        Func<Client110DumplingHouseState, Client110DumplingHouseState> update, string? completion, CancellationToken token)
    {
        if (!DumplingHouseEnabled || account.Selected is not {} selected || account.OwnerGuid == Guid.Empty)
            throw new LocalEntryLeaseException();
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, account.Account, token);
            using var fence = LocalCommand(write, """
                SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch AND selected_id=@character
                """);
            fence.Parameters.AddWithValue("@account", account.Account);
            fence.Parameters.AddWithValue("@owner", OwnerBytes(account.OwnerGuid));
            fence.Parameters.AddWithValue("@epoch", account.Epoch);
            fence.Parameters.AddWithValue("@character", selected.Id);
            if (await fence.ExecuteScalarAsync(token) is null) throw new LocalEntryLeaseException();
            var key = DumplingKey(account.Account);
            var previous = await ReadReturnValueAsync<Client110DumplingHouseState>(write.Connection, write.Transaction, key, token) ?? new();
            // Normal dungeon settlements already have their own durable result receipt.
            // Managed party content needs a receipt per character and authoritative completion.
            string? receipt = completion is null ? null : $"{key}:clear:{selected.Id}:{completion}";
            var repeated = receipt is not null && await ReadReturnValueAsync<string>(write.Connection, write.Transaction, receipt, token) is not null;
            var next = repeated ? previous : update(previous);
            next.ValidateStock();
            if (next.RestaurantCoins < 0)
                throw new InvalidDataException("Invalid restaurant update");
            if (previous != next) await SaveReturnValueAsync(write, key, next, token);
            if (receipt is not null && !repeated) await SaveReturnValueAsync(write, receipt, "credited", token);
            write.Commit(); write.Dispose(); write = null;
            return next;
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException) throw new LocalEntryPersistenceException("DumplingHouse", error);
            throw;
        }
    }

    private async Task RefillDumplingsForSettlementAsync(MySqlWriteTransaction write, LocalAccountSnapshot account,
        LocalCharacter character, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
    {
        if (!DumplingHouseEnabled || account.Selected is not {} selected || selected.Id != character.Id) return;
        var oldMail = selected.Gameplay.Mailbox.DeliveryReceipts;
        var newMail = character.Gameplay.Mailbox.DeliveryReceipts;
        if (ReferenceEquals(before.Receipts, next.Receipts) && ReferenceEquals(oldMail, newMail)) return;

        string gaePrefix = $"client110:gaebolg:{character.Id}:";
        var finalAwards = new HashSet<string>(StringComparer.Ordinal);
        if (!ReferenceEquals(oldMail, newMail))
            foreach (string identity in newMail.Keys)
                if (identity.StartsWith(gaePrefix, StringComparison.Ordinal) && !oldMail.ContainsKey(identity))
                    finalAwards.Add(identity);
        int total = 0;
        foreach (var receipt in LocalReceiptChanges.NewReceipts(before, next))
        {
            if (receipt.Revision != 0) continue;
            const string direct = "direct-reward:";
            if (receipt.Key.StartsWith(direct + gaePrefix, StringComparison.Ordinal))
            {
                finalAwards.Add(receipt.Key[direct.Length..]);
                continue;
            }
            if (_mainMissionCatalog is not {} catalog || !receipt.Key.StartsWith("dungeon-settlement:v1:", StringComparison.Ordinal)
                || !receipt.Key.EndsWith(":result", StringComparison.Ordinal)) continue;
            var result = JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input);
            if (result is null || result.Owner != account.OwnerGuid || result.Epoch != account.Epoch
                || result.CharacterId != before.CharacterId || result.RunId == Guid.Empty || result.Dungeon > int.MaxValue
                || receipt.Key != $"dungeon-settlement:v1:{result.Owner:N}:{result.Epoch}:{result.CharacterId}:{result.RunId:N}:result")
                continue;
            total = checked(total + Client110DumplingHouseClears.SettlementCount(result.Dungeon, catalog));
        }
        // F4 is authoritative when its direct reward or mailbox overflow commits.
        // A split bag/mail delivery in the same transaction still represents one clear.
        total = checked(total + 30 * finalAwards.Count);
        if (total == 0) return;
        var key = DumplingKey(account.Account);
        var previous = await ReadReturnValueAsync<Client110DumplingHouseState>(write.Connection, write.Transaction, key, token) ?? new();
        var refilled = previous.Refill(total);
        if (refilled != previous) await SaveReturnValueAsync(write, key, refilled, token);
    }
}
