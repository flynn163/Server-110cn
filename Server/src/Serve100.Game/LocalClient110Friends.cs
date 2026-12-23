using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalClient110FriendIdentity>? Client110Friends { get; init; }
}

public sealed record LocalClient110FriendIdentity(byte Server, ushort Character, string Account, uint Created)
{
    public static LocalClient110FriendIdentity From(byte server, LocalAccountSnapshot account, LocalCharacter character)
        => new(server, character.Id, account.Account, character.Created);

    public bool Matches(LocalAccountSnapshot account, LocalCharacter character, byte server)
        => Server == server && Character == character.Id && Account == account.Account && Created == character.Created;
}

public interface ILocalClient110FriendDirectory
{
    Task<IReadOnlyList<LocalSocialCharacter>> ReadClient110FriendTargetsAsync(
        IReadOnlyList<ushort> characters, CancellationToken token);
}

public enum LocalClient110FriendAction { List, Add, Remove }
public enum LocalClient110FriendStatus { Listed, Added, AlreadyAdded, Removed, RemovalMissing, Rejected, LeaseLost, PersistenceFailure }

public readonly record struct LocalClient110FriendRecipient(string? Account, long? Epoch, ushort? Character, uint? Created, long? Selection)
{
    public static LocalClient110FriendRecipient Capture(SessionSnapshot snapshot)
    {
        var account = snapshot.Get<LocalAccountSnapshot>();
        return new(account?.Account, account?.Epoch, account?.Selected?.Id, account?.Selected?.Created,
            snapshot.Get<LocalChannelState>()?.SelectionGeneration);
    }

    public bool Current(GameSession session)
        => session.Snapshot is { Active: true } live && live.Get<LocalAccountSnapshot>() is { } account
            && LocalEntryRules.Owns(account, session.Id) && this == Capture(live);
}

public sealed record LocalClient110FriendCommand(LocalClient110FriendAction Action, byte Server, string? Name = null) : SessionCommand
{
    public LocalClient110FriendRecipient? Requester { get; init; }
}

public sealed record LocalClient110FriendOutcome(LocalClient110FriendStatus Status, LocalAccountSnapshot Account,
    IReadOnlyList<LocalSocialCharacter> Friends, LocalSocialCharacter? Target = null,
    LocalAssetsSnapshot? Assets = null, string? Reason = null) : IModuleOutcome
{
    string IModuleOutcome.Status => Status.ToString();
    public ImmutableArray<IModuleState> StateChanges => Assets is null ? [] : [Account, Assets];
}

public sealed class LocalClient110FriendExecutor(ILocalAssetsStore assetsStore, ILocalClient110FriendDirectory directory,
    ILocalSocialTransferStore socialLookup, ICommandExecutor inner) : ICommandExecutor
{
    public const int Capacity = 64;

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not LocalClient110FriendCommand request)
            return await inner.ExecuteAsync(command, context, token);

        var snapshot = context.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Failure(LocalClient110FriendStatus status, string reason)
            => new("LocalClient110Friends", new LocalClient110FriendOutcome(status, account, [], Reason: reason));
        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Failure(LocalClient110FriendStatus.LeaseLost, "Friend list owner is retired");
        if (request.Requester is { } original && original != LocalClient110FriendRecipient.Capture(snapshot))
            return Failure(LocalClient110FriendStatus.Rejected, "Friend list selection changed while queued");
        var scene = LocalChannelTownScene.CaptureTown(context, account);
        bool listReady = request.Action == LocalClient110FriendAction.List
            && (account.Phase == LocalEntryPhase.TownReady
                || account.Phase == LocalEntryPhase.Selected && snapshot.Get<LocalChannelState>() is { Ready: true });
        if (account.Selected is not { } selected || request.Server != 1
            || !listReady && (LocalChannelTownScene.RequiresScene(context) && scene is null
                || !LocalAssetsRules.CanMove(account, snapshot.Get<LocalDungeonState>(), snapshot.Get<LocalTownRecovery>(), scene)))
            return Failure(LocalClient110FriendStatus.Rejected, "Friend list requires a ready local character");

        try
        {
            var before = await assetsStore.ReadAssetsAsync(account, token);
            LocalAssetsRules.Validate(before, account);
            var saved = selected.Gameplay.Client110Friends ?? [];
            if (saved.IsDefault || saved.Length > Capacity || saved.Any(friend => friend is null
                || friend.Server != request.Server || friend.Character == 0 || string.IsNullOrEmpty(friend.Account))
                || saved.Select(friend => friend.Character).Distinct().Count() != saved.Length)
                return Failure(LocalClient110FriendStatus.Rejected, "Saved friend list is invalid");

            IReadOnlyList<LocalSocialCharacter> targets = saved.IsEmpty ? [] : await directory.ReadClient110FriendTargetsAsync(
                saved.Select(friend => friend.Character).ToArray(), token);
            var current = targets.Where(target => saved.Any(friend =>
                friend.Matches(target.Account, target.Character, request.Server))).ToList();
            if (request.Action == LocalClient110FriendAction.List)
                return new("LocalClient110Friends", new LocalClient110FriendOutcome(LocalClient110FriendStatus.Listed, account, current));

            if (request.Name is not { } name || !LocalPlayerMailRules.TextFits(name, 19, 19) || string.IsNullOrWhiteSpace(name))
                return Failure(LocalClient110FriendStatus.Rejected, "Invalid friend name");

            var target = await socialLookup.FindSocialCharacterAsync(name, token);
            if (target is null && request.Action == LocalClient110FriendAction.Remove)
                return new("LocalClient110Friends", new LocalClient110FriendOutcome(
                    LocalClient110FriendStatus.RemovalMissing, account, current));
            if (target is null || target.Character.Id == selected.Id)
                return Failure(LocalClient110FriendStatus.Rejected, "Friend does not exist or matches the current character");
            var targetIdentity = LocalClient110FriendIdentity.From(request.Server, target.Account, target.Character);
            int index = current.FindIndex(friend => targetIdentity.Matches(friend.Account, friend.Character, request.Server));

            bool adding = request.Action == LocalClient110FriendAction.Add;
            // UID lookup and name lookup can straddle a delete/recreate or rename.
            // A mixed generation must not be persisted as two rows in the same list.
            if (adding && index < 0 && current.Any(row => row.Character.Id == target.Character.Id
                || LocalEntryRules.NameKey(row.Character.Name) == LocalEntryRules.NameKey(target.Character.Name)))
                return Failure(LocalClient110FriendStatus.Rejected, "Friend identity changed during lookup");
            if (adding && index >= 0)
                return new("LocalClient110Friends", new LocalClient110FriendOutcome(
                    LocalClient110FriendStatus.AlreadyAdded, account, current, target));
            if (adding && current.Count >= Capacity)
                return Failure(LocalClient110FriendStatus.Rejected, "Friend list is full");
            if (!adding && index < 0)
                return new("LocalClient110Friends", new LocalClient110FriendOutcome(
                    LocalClient110FriendStatus.RemovalMissing, account, current));

            if (adding)
                current.Add(target);
            else
                current.RemoveAt(index);
            var identities = current.OrderBy(friend => friend.Character.Id)
                .Select(friend => LocalClient110FriendIdentity.From(request.Server, friend.Account, friend.Character))
                .ToImmutableArray();
            var changed = selected with { Gameplay = selected.Gameplay with { Client110Friends = identities } };
            var write = scene is null
                ? await assetsStore.PrepareGameplayChangeAsync(account, before, changed, before, token)
                : await assetsStore.PrepareTownSceneGameplayChangeAsync(account, before, changed, before, scene, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, changed, before);
                var status = adding ? LocalClient110FriendStatus.Added : LocalClient110FriendStatus.Removed;
                var success = new CommandEffect("LocalClient110Friends",
                    new LocalClient110FriendOutcome(status, write.ProposedAccount, current, target, write.ProposedAssets));
                return new("LocalClient110Friends", Prepared: new LocalDungeonPreparedEffect(write, success,
                    Failure(LocalClient110FriendStatus.PersistenceFailure, "Friend list commit failed")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException)
        {
            return Failure(LocalClient110FriendStatus.LeaseLost, "Friend list owner is retired");
        }
        catch (LocalEntryPersistenceException error)
        {
            return Failure(LocalClient110FriendStatus.PersistenceFailure, error.Phase);
        }
        catch (InvalidDataException error)
        {
            return Failure(LocalClient110FriendStatus.Rejected, error.Message);
        }
    }
}
