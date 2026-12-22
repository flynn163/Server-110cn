using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    // Low nibble: completed objectives. High nibble: corresponding rewards delivered.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte Dusky2666 { get; init; }
}

public static class Client110DuskyEvent
{
    public const ushort Id = 2666;
    public static ReadOnlySpan<uint> Rewards => [490033765, 490034090, 490034091, 490034092];

    public static byte Credit(byte state, bool finalClear, bool liberation, int members)
    {
        if (!finalClear || members is < 1 or > 4) return state;
        int mask = liberation ? 3 : 1;
        return (byte)(state | mask | (members == 4 ? mask << 2 : 0));
    }

    public static bool Available(byte state, int row) =>
        (uint)row < 4 && ((state >> row) & 17) == 1;

    public static LocalGameplayProfile Claim(LocalCharacter character, int row, ILocalItemTemplates items, DateTimeOffset now)
    {
        var profile = character.Gameplay;
        if (!Available(profile.Dusky2666, row)) throw new InvalidDataException("Reward unavailable");
        var template = items.Get(Rewards[row]) ?? throw new InvalidDataException("Missing reward template");
        var grant = LocalGiftBoxRules.Grant(template, 1, now);
        const string title = "抵御毁灭之幽暗";
        var delivery = LocalMailboxRules.Deliver(character.Id, profile.Mailbox, $"dusky-2666:{character.Id}:{row}",
            new LocalSystemMailDraft(title, title, "[抵御毁灭之幽暗]活动奖励已送达， 请注意查收。", 0, [grant]),
            checked((uint)now.ToUnixTimeSeconds()));
        return profile with { Mailbox = delivery.Next, Dusky2666 = (byte)(profile.Dusky2666 | (16 << row)) };
    }
}

public sealed record Dusky2666Clear(Guid Owner, long Epoch, ushort Character, bool Liberation, int Members) : SessionCommand;
public sealed record Dusky2666Reward(ushort Character, int Row, bool Refresh) : SessionCommand;
public sealed record Dusky2666Result(string Status, LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Assets = null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges => Account != null && Assets != null ? [Account, Assets] : [];
}

public sealed class Client110DuskyEventExecutor(ILocalAssetsStore store, ILocalItemTemplates items,
    Func<bool> enabled, ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (Dusky2666Clear or Dusky2666Reward))
            return await inner.ExecuteAsync(command, context, token);
        static CommandEffect Result(string status) => new("Dusky2666", new Dusky2666Result(status));
        var account = context.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Level: >= 110 } character || !LocalEntryRules.Owns(account, context.SessionId)
            || !enabled()) return Result("Inactive");
        try
        {
            var profile = character.Gameplay;
            if (command is Dusky2666Clear clear)
            {
                if (clear.Owner != account.OwnerGuid || clear.Epoch != account.Epoch || clear.Character != character.Id)
                    return Result("Stale");
                byte state = Client110DuskyEvent.Credit(profile.Dusky2666, true, clear.Liberation, clear.Members);
                if (state == profile.Dusky2666) return Result("Unchanged");
                profile = profile with { Dusky2666 = state };
            }
            else
            {
                var reward = (Dusky2666Reward)command;
                if (reward.Character != character.Id || (uint)reward.Row >= 4) return Result("Rejected");
                if (reward.Refresh) return Result("Refresh");
                profile = Client110DuskyEvent.Claim(character, reward.Row, items, DateTimeOffset.UtcNow);
            }
            var before = await store.ReadAssetsAsync(account, token);
            LocalAssetsRules.Validate(before, account);
            var next = character with { Gameplay = profile };
            var write = await store.PrepareGameplayChangeAsync(account, before, next, before, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, next, before);
                var success = new CommandEffect("Dusky2666", new Dusky2666Result("Saved", write.ProposedAccount, write.ProposedAssets));
                return new("Dusky2666", Prepared: new LocalDungeonPreparedEffect(write, success, Result("Rollback")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException or OverflowException)
        {
            return Result(ex.GetType().Name);
        }
    }
}
