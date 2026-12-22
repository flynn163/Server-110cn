using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110LegionPreBakalModule
{
    private sealed class ManagedDungeonEntry(RouteContext context, ushort sequence)
    {
        public RouteContext Context { get; } = context;
        public ushort Sequence { get; } = sequence;
        public List<byte[]> Frames { get; } = [];
        public LocalDungeonState? Selected { get; set; }
        public LocalDungeonOutcome? Entered { get; set; }
        public bool PublicationAttempted { get; set; }

        public bool IsCurrentRun() => Context.Session.Snapshot.Active
            && Context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == Entered!.Run.RunId;
    }

    private static bool IsManagedEntryRosterCurrent(RuntimeState runtime, LegionPartyScope scope, RouteContext leader)
    {
        if (scope.OnlineMembers.Any(member =>
            !TryGetCharacter(member.Context, out var account, out var character)
            || account.OwnerGuid != member.Account.OwnerGuid
            || account.Epoch != member.Account.Epoch
            || character.Id != member.Character.Id))
            return false;

        var identity = LocalPartyModule.CaptureScope(leader.Session, leader.ChannelId, ready: false);
        var current = identity is null ? null : runtime.Parties?.For(identity);
        return scope.Roster is null
            ? current is null
            : current is not null
                && current.Generation == scope.Roster.Generation
                && current.Version == scope.Roster.Version
                && current.Leader == leader.Session.Id
                && current.Members.Length == scope.OnlineMembers.Count
                && current.Members.All(member => member.Identity.IsCurrent(ready: false));
    }

    private static async ValueTask<string?> TryEnterManagedDungeonForPartyAsync(
        RuntimeState runtime,
        LegionPartyScope scope,
        RouteContext leaderContext,
        ushort sequence,
        uint targetDungeon,
        Func<bool> attemptIsCurrent,
        Func<ManagedDungeonEntry, ValueTask<bool>> publishLeader,
        CancellationToken token,
        byte[]? legionTimerN1474 = null,
        Action<ManagedDungeonEntry>? prepareFrames = null,
        ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit,
        short duskyOperation = 0)
    {
        if (!IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
            return "Party roster changed or a member is offline";

        var entries = new List<ManagedDungeonEntry>(scope.OnlineMembers.Count) { new(leaderContext, sequence) };
        foreach (var member in scope.OnlineMembers)
        {
            if (member.Context.Session != leaderContext.Session)
            {
                if (member.Context.TrySendBatch is null)
                    return "Party member has no entry delivery channel";
                entries.Add(new(member.Context, 0));
            }
        }

        if (entries.Any(entry => entry.Context.Session.Snapshot.Get<LocalDungeonState>() is
            { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }))
            return "A party member already has an active dungeon";

        LocalDungeonPlanningIdentity? sharedIdentity = null;
        bool published = false;
        try
        {
            foreach (var entry in entries)
            {
                if (!attemptIsCurrent() || !IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
                    return "Party roster or raid attempt changed during admission";

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };

                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                    capture, entry.Sequence, quests: null, token, triggerLabel: "Legion managed entry");

                // Town recovery is already committed and must be projected even when the new entry is rejected.
                if (entry.Frames.Count > 0)
                {
                    if (entry.Context.Session == leaderContext.Session)
                    {
                        foreach (var frame in entry.Frames)
                            await entry.Context.SendAsync(frame, token);
                    }
                    else if (!entry.Context.TrySendBatchChunked(entry.Frames, () => entry.Context.Session.Snapshot.Active))
                    {
                        return "Party member town recovery frames could not be queued";
                    }
                    entry.Frames.Clear();
                }

                token.ThrowIfCancellationRequested();
                var beforeTownSnapshot = entry.Context.Session.Snapshot;
                var beforeSelect = beforeTownSnapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
                if (beforeSelect.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                    return "A party member entered another dungeon during admission";

                // Once queued, observe the session owner's commit result before
                // reacting to route cancellation. A canceled wait can outlive a COMMIT.
                var select = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(targetDungeon)
                    {
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = beforeSelect
                    },
                    CancellationToken.None);
                if (select.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged } selection)
                    return $"Character {entry.Context.Session.Id} selection rejected: {select.Outcome?.Status}";

                if (selection.Result == LocalDungeonStatus.SelectorOpened)
                    entry.Selected = selection.Run;
                token.ThrowIfCancellationRequested();

                var admit = await entry.Context.Session.SubmitAsync(
                    new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0)
                    {
                        DuskyOperation = duskyOperation,
                        DirectMoveReplaceActive = true,
                        ExpectedPriorRun = selection.Run,
                        SharedIdentity = sharedIdentity,
                        ActorFirstAlignModulus = scope.IsMultiMemberParty ? 8 : 1,
                        ActorFirstAlignRemainder = scope.IsMultiMemberParty ? (int)(scope.LeaderSlot % 8) : 0
                    },
                    CancellationToken.None);

                if (admit.Outcome is not LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } entered)
                    return $"Character {entry.Context.Session.Id} entry rejected: {(admit.Outcome as LocalDungeonOutcome)?.Reason ?? admit.Outcome?.Status}";

                entry.Entered = entered;
                Client110SocialModule.NotifyTownDepartureIfNeeded(beforeTownSnapshot, entry.Context, runtime.Parties);
                token.ThrowIfCancellationRequested();
                var run = entered.Run;
                if (run.RunId == Guid.Empty || run.Definition?.Id != targetDungeon
                    || (sharedIdentity is { } expected && run.RunId != expected.RunId)
                    || !entry.IsCurrentRun())
                    return "Committed dungeon does not match the prepared party run";
                sharedIdentity ??= new LocalDungeonPlanningIdentity(run.RunId, run.Seed, run.ActorFirst, run.StartedAtTimestamp);
            }

            if (!attemptIsCurrent() || !IsManagedEntryRosterCurrent(runtime, scope, leaderContext))
                return "Party roster or raid attempt changed during admission";

            foreach (var entry in entries)
            {
                prepareFrames?.Invoke(entry);

                var capture = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                {
                    SendAsync = (frame, _) =>
                    {
                        entry.Frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                    {
                        if (member.Context.Session == entry.Context.Session)
                            continue;
                        var peerView = LocalEntryModule.View(member.Character);
                        entry.Frames.Add(EncodeNoticeFrame(2, entry.Sequence,
                            LocalActorProjection.Client110Mode0(capture, member.Context.Session.Snapshot, peerView)));
                        entry.Frames.Add(EncodeNoticeFrame(2, entry.Sequence,
                            LocalActorProjection.Client110PeerMode1(capture, member.Context.Session.Snapshot, member.Context.Session.Id, peerView)));
                    }

                    foreach (var member in scope.OnlineMembers)
                        entry.Frames.Add(EncodeNoticeFrame(3, entry.Sequence, LocalDungeonPackets.State(member.Character.Id)));
                }
                if (scope.Roster is not null)
                    entry.Frames.Add(EncodeNoticeFrame(26, entry.Sequence, LocalPartyP2pPackets.Host(scope.LeaderSlot)));

                entry.Frames.Add(EncodeNoticeFrame(27, entry.Sequence, Client110DungeonPackets.EmptyN27()));
                await Client110DungeonModule.SendEntryCoreAsync(
                    entry.Entered!, capture, entry.Sequence, acknowledgeEntry: false, token, consumableLimit: consumableLimit);
                if (scope.IsMultiMemberParty)
                {
                    foreach (var member in scope.OnlineMembers)
                        entry.Frames.Add(EncodeNoticeFrame(3, entry.Sequence, LocalDungeonPackets.State(member.Character.Id)));
                }
                if (legionTimerN1474 is not null)
                    entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionTimerNoticeOpcode, entry.Sequence, legionTimerN1474));
            }

            token.ThrowIfCancellationRequested();
            bool CanPublish() => !token.IsCancellationRequested && attemptIsCurrent() && IsManagedEntryRosterCurrent(runtime, scope, leaderContext);
            foreach (var entry in entries.Skip(1))
            {
                entry.PublicationAttempted = true;
                if (!CanPublish() || !entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun))
                    return "Party member entry frames could not be queued";
            }

            if (!CanPublish())
                return "Party roster or raid attempt changed before entry delivery";

            entries[0].PublicationAttempted = true;
            if (!await publishLeader(entries[0]))
                return "Leader entry frames could not be queued";

            if (entries[0].Entered?.Run is { Definition.IndividualMapMovement: true, Room: { } startRoom } enteredRun)
            {
                lock (scope.AuthoritativeState.SyncRoot)
                {
                    scope.AuthoritativeState.ResetCreatedRoomsForRun(
                        enteredRun.RunId,
                        (startRoom.X, startRoom.Y),
                        entries.Select(e => e.Context.Session.Id));
                }
            }

            published = true;
            return null;
        }
        catch (Exception ex) when ((ex is NotSupportedException or InvalidDataException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
            && entries.All(entry => entry.Context.Session.UncertainCommit is null))
        {
            return ex.Message;
        }
        finally
        {
            if (!published)
            {
                foreach (var entry in entries)
                    await RollBackManagedDungeonEntryAsync(entry);
            }
        }
    }

    private static async ValueTask<bool> PublishManagedEntryAsync(ManagedDungeonEntry entry, CancellationToken token, bool batch = true)
    {
        if (batch && entry.Context.TrySendBatch is not null)
            return entry.Context.TrySendBatchChunked(entry.Frames, entry.IsCurrentRun);

        foreach (var frame in entry.Frames)
        {
            if (!entry.IsCurrentRun())
                return false;
            await entry.Context.SendAsync(frame, token);
        }

        return true;
    }

    private static async ValueTask RollBackManagedDungeonEntryAsync(ManagedDungeonEntry entry)
    {
        var context = entry.Context;
        if (!context.Session.Snapshot.Active || (entry.Selected is null && entry.Entered is null))
            return;

        try
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (entry.Entered is { } entered && run?.RunId == entered.Run.RunId
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            {
                if (run.Phase == LocalDungeonPhase.Loading)
                {
                    await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), CancellationToken.None);
                    run = context.Session.Snapshot.Get<LocalDungeonState>();
                    if (run?.RunId != entered.Run.RunId || run.Phase != LocalDungeonPhase.Ready)
                        return;
                }
            }
            else if (run is not { Phase: LocalDungeonPhase.Selecting } || !ReferenceEquals(run, entry.Selected))
            {
                return;
            }

            var effect = await context.Session.SubmitAsync(
                entry.Entered is null ? new LocalDungeonSelectionReturnCommand() : new LocalDungeonReturnCommand(),
                CancellationToken.None);
            if (effect.Outcome is not LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } returned })
            {
                await context.RecordResultAsync("Client110ManagedEntryRecoveryRejected", effect.Outcome?.Status ?? "Missing return outcome");
                return;
            }

            if (entry.PublicationAttempted)
            {
                var actor = LocalEntryModule.View(returned);
                if (context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobby })
                    actor = actor with { Town = checked((byte)lobby.Town), Area = checked((byte)lobby.Area), X = lobby.X, Y = lobby.Y, Direction = lobby.Direction, AreaState = 0 };
                var area = EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, entry.Sequence, Client110EntryPackets.Area(actor));
                var town = EncodeNoticeFrame(LocalEntryPackets.TownOpcode, entry.Sequence, Client110EntryPackets.Town(actor));
                if (context.TrySendBatch is not null)
                {
                    if (!context.TrySendBatchChunked([area, town], () => context.Session.Snapshot.Active))
                        await context.RecordResultAsync("Client110ManagedEntryRecoveryDeliveryFailed", "Town recovery frames could not be queued");
                }
                else
                {
                    await context.SendAsync(area, CancellationToken.None);
                    await context.SendAsync(town, CancellationToken.None);
                }
            }
        }
        catch (Exception ex)
        {
            await context.RecordResultAsync("Client110ManagedEntryRecoveryFailed", ex.ToString());
        }
    }

    private static async ValueTask EnterFollowerIntoManagedDungeonAsync(
        RouteContext peer,
        uint targetDungeon,
        byte hostSlot,
        LocalDungeonPlanningIdentity? sharedIdentity,
        CancellationToken token,
        LegionPartyScope? scope = null,
        byte[]? legionTimerN1474 = null)
    {
        if (!peer.Session.Snapshot.Active || peer.TrySendBatch is null)
            return;

        var existingRun = peer.Session.Snapshot.Get<LocalDungeonState>();
        if (existingRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
            return;

        var captured = new List<byte[]>();
        var captureCtx = Client110DungeonModule.WithBridgeFlag(peer) with
        {
            SendAsync = (frame, _) =>
            {
                captured.Add(frame);
                return ValueTask.CompletedTask;
            }
        };

        await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
            captureCtx, sequence: 0, quests: null, token, triggerLabel: "Legion FollowerEnter");

        LocalDungeonOutcome? peerOutcome = null;
        try
        {
            var selectEffect = await peer.Session.SubmitAsync(
                new LocalDungeonSelectCommand(targetDungeon) { DirectMoveReplaceActive = true },
                token);
            if (selectEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged })
            {
                var enterEffect = await peer.Session.SubmitAsync(
                    new LocalDungeonEnterCommand(targetDungeon, NormalOptions: true, QuestHint: 0)
                    {
                        DirectMoveReplaceActive = true,
                        SharedIdentity = sharedIdentity,
                        ActorFirstAlignModulus = scope is { IsMultiMemberParty: true } ? 8 : 1,
                        ActorFirstAlignRemainder = scope is { IsMultiMemberParty: true } ? (int)(hostSlot % 8) : 0
                    },
                    token);
                if (enterEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed } committed)
                    peerOutcome = committed;
            }
        }
        catch (NotSupportedException)
        {
            return;
        }

        if (peerOutcome is null)
            return;

        if (scope is { OnlineMembers.Count: >= 2 })
        {
            foreach (var member in scope.OnlineMembers)
            {
                if (member.Context.Session == peer.Session)
                    continue;
                var otherView = LocalEntryModule.View(member.Character);
                captured.Add(EncodeNoticeFrame(2, 0, LocalActorProjection.Client110Mode0(captureCtx, member.Context.Session.Snapshot, otherView)));
                captured.Add(EncodeNoticeFrame(2, 0, LocalActorProjection.Client110PeerMode1(captureCtx, member.Context.Session.Snapshot, member.Context.Session.Id, otherView)));
            }
            foreach (var member in scope.OnlineMembers)
            {
                captured.Add(EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(member.Character.Id)));
            }
        }

        captured.Add(EncodeNoticeFrame(26, 0, LocalPartyP2pPackets.Host(hostSlot)));
        captured.Add(EncodeNoticeFrame(27, 0, Client110DungeonPackets.EmptyN27()));
        await Client110DungeonModule.SendEntryCoreAsync(
            peerOutcome, captureCtx, sequence: 0, acknowledgeEntry: false, token);

        if (scope is { OnlineMembers.Count: >= 2 })
        {
            foreach (var member in scope.OnlineMembers)
                captured.Add(EncodeNoticeFrame(3, 0, LocalDungeonPackets.State(member.Character.Id)));
        }

        if (legionTimerN1474 is not null)
        {
            captured.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.LegionTimerNoticeOpcode, 0, legionTimerN1474));
        }

        if (captured.Count > 0)
            peer.TrySendBatchChunked(captured, () => peer.Session.Snapshot.Active);
    }
}
