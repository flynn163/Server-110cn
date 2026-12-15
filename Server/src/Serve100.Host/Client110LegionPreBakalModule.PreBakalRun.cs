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
    private static string BuildPreBakalMemberKey(LocalAccountSnapshot account, LocalCharacter character)
        => $"{account.Account}:{character.Id}";

    private static bool IsPreBakalTimedOutLocked(CharacterContentState state, RuntimeState runtime)
    {
        if (state.PreBakalState != PreBakalStateInProgress || state.PreBakalStartedAtUtc is not { } started)
            return false;
        long elapsed = (long)(runtime.Clock() - started).TotalSeconds;
        return elapsed >= runtime.Catalog.PreBakal.TimeLimitSeconds;
    }

    private static LocalCharacterView BuildPreBakalWaitingAreaActor(LocalCharacter character)
        => LocalEntryModule.View(character) with
        {
            Town = PreBakalWaitingTown,
            Area = PreBakalWaitingArea,
            X = PreBakalWaitingX,
            Y = PreBakalWaitingY,
            Direction = 0,
            AreaState = 0
        };

    private static async ValueTask SyncPreBakalClearedRoomsToPartyRunsAsync(
        LegionPartyScope scope,
        ImmutableArray<(byte X, byte Y)> rooms,
        bool markDungeonCleared,
        uint preBakalDungeonId,
        CancellationToken token)
    {
        if (rooms.IsDefaultOrEmpty && !markDungeonCleared)
            return;

        foreach (var member in scope.OnlineMembers)
        {
            var memberSession = member.Context.Session;
            if (!memberSession.Snapshot.Active)
                continue;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                || dgnId != preBakalDungeonId)
                continue;
            try
            {
                await memberSession.SubmitAsync(new LocalDungeonSyncClearedRoomsCommand(rooms, markDungeonCleared), token);
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    private static async ValueTask TriggerPreBakalAutoReviveDeadPeersAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token)
    {
        var state = scope.AuthoritativeState;
        uint preBakalId = runtime.Catalog.PreBakal.DungeonId;

        foreach (var member in scope.OnlineMembers)
        {
            var memberSession = member.Context.Session;
            if (!memberSession.Snapshot.Active)
                continue;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            if (memberRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId, Death: not null }
                || dgnId != preBakalId)
                continue;

            bool quotaAvailable;
            lock (state.SyncRoot)
            {
                quotaAvailable = state.PreBakalAutoReviveUsed < PreBakalAutoReviveMaxCount;
            }
            if (!quotaAvailable)
                break;

            try
            {
                var effect = await memberSession.SubmitAsync(new LocalPhaseRevivalCommand(member.Character.Id), token);
                if (effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Revived })
                {
                    lock (state.SyncRoot)
                    {
                        state.PreBakalAutoReviveUsed++;
                    }
                    byte[] n32 = LocalRevivalPackets.State(member.Character.Id, alive: true);
                    if (member.Context.Session == senderContext.Session)
                        await SendNoticeFrameAsync(senderContext, 32, sequence, n32, token);
                    else if (member.Context.TrySendBatch is { } enqueue)
                        enqueue([EncodeNoticeFrame(32, 0, n32)], () => memberSession.Snapshot.Active);
                    BroadcastLifeStateToPartyPeers(scope, member.Context, n32);
                }
            }
            catch (NotSupportedException) { }
            catch (InvalidDataException) { }
        }
    }

    /// <summary>
    /// 严格按 DNF.exe 0xe163b0 / 0xe16c2f / 0xe1a320 铁律将开战单人/全队安全送回等待区 (161, 2)：
    /// 先在副本内补发 N2292（写入 PreBakalMgr+0x3e8，避免 0x229 打开后被 0xe16942 跳过），
    /// 再发 N2290(state=5, subState=1/2) + N2291，最后执行 LocalDungeonReturnCommand + 下发 Area/Town(161, 2)。
    /// </summary>
    private static async ValueTask ReturnPartyToPreBakalWaitingAreaAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token,
        uint targetState,
        uint targetSubState,
        bool includeCounts = false)
    {
        var state = scope.AuthoritativeState;
        byte[]? cached2292;
        lock (state.SyncRoot)
        {
            state.PreBakalState = targetState;
            state.PreBakalSubState = targetSubState;
            cached2292 = targetSubState == PreBakalSubStateVictory ? state.LastPreBakalRewardNotice : null;
        }

        var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
        uint preBakalId = runtime.Catalog.PreBakal.DungeonId;

        foreach (var member in scope.OnlineMembers)
        {
            var memberContext = member.Context;
            var memberSession = memberContext.Session;
            if (!memberSession.Snapshot.Active)
                continue;

            bool isSender = memberSession == senderContext.Session;
            var memberRun = memberSession.Snapshot.Get<LocalDungeonState>();
            bool inPreBakalRun = memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dgnId }
                && dgnId == preBakalId;

            LocalCharacter? returnedChar = null;
            if (inPreBakalRun)
            {
                try
                {
                    if (memberRun!.Phase == LocalDungeonPhase.Loading)
                        await memberSession.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    var returnEffect = await memberSession.SubmitAsync(new LocalDungeonReturnCommand(), token);
                    if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Account.Selected: { } ch })
                        returnedChar = ch;
                }
                catch (NotSupportedException) { }
                catch (InvalidDataException) { }
            }

            if (isSender)
            {
                if (cached2292 is not null)
                    await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, sequence, cached2292, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(senderContext, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
                if (includeCounts)
                    await SendPreBakalCountNoticesAsync(senderContext, sequence, member.OwnState, runtime, token);
                if (returnedChar is not null)
                {
                    var waitingActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    await SendNoticeFrameAsync(senderContext, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(waitingActor), token);
                    await SendNoticeFrameAsync(senderContext, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(waitingActor), token);
                }
                continue;
            }

            if (memberContext.TrySendBatch is not null)
            {
                var frames = new List<byte[]>(8);
                if (cached2292 is not null)
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, 0, cached2292));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info2290));
                frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge2291));
                if (includeCounts)
                {
                    var (n537, n1434) = BuildPreBakalCountFrames(member.OwnState, runtime);
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DungeonEntryCountNoticeOpcode, 0, n537));
                    frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode, 0, n1434));
                }
                if (returnedChar is not null)
                {
                    var waitingActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    frames.Add(EncodeNoticeFrame(LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(waitingActor)));
                    frames.Add(EncodeNoticeFrame(LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(waitingActor)));
                }
                memberContext.TrySendBatchChunked(frames, () => memberSession.Snapshot.Active);
            }
        }
    }

    private static async ValueTask<bool> TryHandlePreBakalTimeoutAsync(
        LegionPartyScope scope,
        RouteContext senderContext,
        ushort sequence,
        RuntimeState runtime,
        CancellationToken token)
    {
        var state = scope.AuthoritativeState;
        bool timedOut;
        lock (state.SyncRoot)
        {
            timedOut = IsPreBakalTimedOutLocked(state, runtime);
        }
        if (!timedOut)
            return false;

        await ReturnPartyToPreBakalWaitingAreaAsync(
            scope,
            senderContext,
            sequence,
            runtime,
            token,
            targetState: PreBakalStateReward,
            targetSubState: PreBakalSubStateFailure,
            includeCounts: true);
        await senderContext.RecordResultAsync("Client110PreBakalTimeoutFailed", $"members={scope.OnlineMembers.Count}");
        return true;
    }
}
