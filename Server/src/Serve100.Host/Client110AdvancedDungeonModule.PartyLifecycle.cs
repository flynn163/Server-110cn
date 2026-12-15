using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    private static async ValueTask SendDirectMoveTeammateStatesAsync(
        RouteContext recipient,
        List<MeisterScopeMember> onlineMembers,
        ushort sequence,
        CancellationToken token)
    {
        if (onlineMembers.Count <= 1) return;
        for (int i = 0; i < onlineMembers.Count; i++)
        {
            var memberPeer = onlineMembers[i].Peer;
            var memberChar = memberPeer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if (memberChar is not null)
                await SendNoticeAsync(recipient, 3, sequence, LocalDungeonPackets.State(memberChar.Id), token);
        }
    }

    private static bool HasDungeonTrulyExited(LocalDungeonState? afterRun, RouteResult innerResult)
    {
        if (innerResult.Outcome is "LocalDungeonSettlementChoicePreview"
            or "LocalDungeonSettlementExitConfirmed"
            or "LocalDungeonSettlementRejected"
            or "LocalPartyDungeonCloseReplay"
            or "LocalRevivalRejected"
            or "LocalRevivalIgnored")
        {
            return false;
        }

        if (afterRun is null or { Phase: LocalDungeonPhase.Idle })
            return true;

        return innerResult.Outcome == "InnerOk";
    }

    private static async ValueTask HandleSimpleSemiRaidExitAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        uint exitedDungeonId,
        bool wasCleared,
        uint now,
        CancellationToken token)
    {
        var state = scope.State;
        uint endSubState = wasCleared ? SemiRaidClearSubState : SemiRaidAbortSubState;
        switch (exitedDungeonId)
        {
            case DcodDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.DcodState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.Dcod || state.DcodState == 2)
                    {
                        state.DcodState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, endSubState, 0, 0, 0, 0, state.DcodAttributes);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                break;
            }

            case WhiteCloudValleyDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.WcvState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.WhiteCloudValley || state.WcvState == 2)
                    {
                        state.WcvState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, endSubState, 0, 0, state.WcvProgressScore, 0, 0,
                            progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info)], token);
                break;
            }

            case SolidarisDungeonId:
            {
                byte[]? info = null;
                lock (state.SyncRoot)
                {
                    if (wasCleared && state.SolidarisState == SemiRaidEndState && state.Active == ActiveKind.None)
                        break;
                    if (wasCleared || state.Active == ActiveKind.Solidaris || state.SolidarisState == 2)
                    {
                        state.SolidarisState = SemiRaidEndState;
                        state.Active = ActiveKind.None;
                        info = BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: endSubState);
                    }
                }
                if (info is not null)
                    await BroadcastNoticesAsync(scope, context, sequence, [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info)], token);
                break;
            }
        }
    }

    private static async ValueTask ResetActiveSemiRaidAsync(
        MeisterScope scope,
        RouteContext context,
        ushort sequence,
        CharacterState state,
        uint now,
        CancellationToken token)
    {
        ActiveKind prior;
        byte[]? resetNotice = null;
        ushort noticeOpcode = 0;

        lock (state.SyncRoot)
        {
            state.CancelStartCountdownLocked();
            prior = state.Active;
            state.Active = ActiveKind.None;
            state.ResetMeisterVoteLocked();
            switch (prior)
            {
                case ActiveKind.Meister:
                    state.MeisterPhase = -1;
                    state.MeisterState = SemiRaidEndState;
                    state.MeisterPhase1Completed = false;
                    state.MeisterPhase1Exited = false;
                    state.MeisterPhase2RewardGranted = false;
                    state.MeisterStartedAtUnix = 0;
                    Array.Clear(state.MeisterPartProgress);
                    state.MeisterClearedGrids.Clear();
                    state.MeisterBossGrids.Clear();
                    noticeOpcode = Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode;
                    resetNotice = BuildMeisterInfo(state, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.Dcod:
                    state.DcodState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, 0, 0, state.DcodAttributes);
                    break;
                case ActiveKind.NoblesseSemi:
                    state.NoblesseSemiState = SemiRaidEndState;
                    state.NoblesseSemiEnteredDungeon = false;
                    noticeOpcode = Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode;
                    resetNotice = BuildNoblesseSemiInfo(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.WhiteCloudValley:
                    state.WcvState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, state.WcvProgressScore, 0, 0,
                        progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty);
                    break;
                case ActiveKind.Solidaris:
                    state.SolidarisState = SemiRaidEndState;
                    noticeOpcode = Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode;
                    resetNotice = BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                    break;
                case ActiveKind.GaeBolg:
                    state.ResetGaeBolgLocked();
                    break;
                case ActiveKind.UnknownForest:
                    state.UnknownForestState = 5;
                    state.UnknownForestSubState = 2;
                    state.UnknownForestCleared = false;
                    state.LastUnknownForestRewardNotice = null;
                    noticeOpcode = Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode;
                    resetNotice = Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 2, 0);
                    break;
            }
        }

        if (prior == ActiveKind.GaeBolg)
        {
            await BroadcastGaeBolgInfoAsync(scope, context, sequence, state, now, token);
            return;
        }

        if (resetNotice is not null)
        {
            await BroadcastNoticesAsync(scope, context, sequence, [(noticeOpcode, resetNotice)], token);
        }
    }

    private static volatile RuntimeState? _activeRuntime;

    internal static async ValueTask NotifyPartyRosterChangedAsync(
        LocalPartyRoster? beforeRoster,
        RouteContext anchorContext,
        CancellationToken token = default)
    {
        if (beforeRoster is null || _activeRuntime is not { } runtime)
            return;
        await ReconcilePartyDepartureCoreAsync(runtime, beforeRoster, anchorContext, 0, runtime.NowUnix(), token);
    }

    private static (ushort Opcode, byte[] Body)? BuildSemiRaidAbortNoticeSnapshotLocked(CharacterState state, uint now, uint senderSlot = 0)
        => state.Active switch
        {
            ActiveKind.Meister => (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                BuildMeisterInfo(state, stateOverride: SemiRaidEndState, now, phaseOverride: -1, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.Dcod => (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2192DcodInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, 0, 0, state.DcodAttributes)),
            ActiveKind.NoblesseSemi => (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode,
                BuildNoblesseSemiInfo(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.WhiteCloudValley => (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(SemiRaidEndState, SemiRaidAbortSubState, 0, 0, state.WcvProgressScore, 0, 0,
                    progressGauge: state.WcvProgressScore, difficulty: state.WcvDifficulty)),
            ActiveKind.Solidaris => (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode,
                BuildSolidarisInfoLocked(state, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState)),
            ActiveKind.UnknownForest => (Client110AdvancedDungeonPackets.UnknownForestInfoNoticeOpcode,
                Client110AdvancedDungeonPackets.N2418UnknownForestInfo(5, 2, 0)),
            ActiveKind.GaeBolg => (Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode,
                BuildGaeBolgInfo(new CharacterState(), now, Math.Min(senderSlot, 3u))),
            _ => null
        };

    private static async ValueTask ReconcilePartyDepartureCoreAsync(
        RuntimeState runtime,
        LocalPartyRoster beforeRoster,
        RouteContext anchorContext,
        ushort sequence,
        uint now,
        CancellationToken token)
    {
        if (!runtime.PartyStates.TryGetValue(beforeRoster.Generation, out var partyState))
            return;

        LocalPartyRoster? currentRoster = null;
        if (runtime.Parties is { } parties && parties.ContainsGeneration(beforeRoster.Generation))
        {
            foreach (var m in beforeRoster.Members)
            {
                if (parties.For(m.Identity) is { } r && r.Generation == beforeRoster.Generation)
                {
                    currentRoster = r;
                    break;
                }
            }
        }

        var remainingSessions = currentRoster?.Members.Select(m => m.Identity.Session.Id).ToHashSet() ?? [];

        // 1) 对离开该队伍且仍在线的玩家，若原队伍有活跃半团本，补发终止包解锁其客户端半团本 UI
        foreach (var member in beforeRoster.Members)
        {
            if (remainingSessions.Contains(member.Identity.Session.Id))
                continue;
            var departedCtx = member.Identity.Session == anchorContext.Session
                ? anchorContext
                : anchorContext.OnlinePeer(member.Identity.Session.Id);
            if (departedCtx is null || !departedCtx.Session.Snapshot.Active || !departedCtx.Client110Bridge)
                continue;

            (ushort Opcode, byte[] Body)? abortNotice;
            lock (partyState.SyncRoot)
                abortNotice = BuildSemiRaidAbortNoticeSnapshotLocked(partyState, now, member.Slot);
            if (abortNotice is { } notice)
                await SendNoticeAsync(departedCtx, notice.Opcode, sequence, notice.Body, token);
        }

        // 2) 若整支队伍已彻底解散（最后 1 人也退队），重置并回收 PartyStates 条目
        if (currentRoster is null || currentRoster.Members.Length == 0)
        {
            lock (partyState.SyncRoot)
            {
                partyState.CancelStartCountdownLocked();
                partyState.ResetMeisterVoteLocked();
                partyState.Active = ActiveKind.None;
            }
            runtime.PartyStates.TryRemove(beforeRoster.Generation, out _);
            return;
        }

        // 3) 若队伍仍有幸存者且存在进行中的 C1991 投票，自动剔除离队者槽位并重算是否全员已同意
        RouteContext? survivorAnchor = null;
        uint survivorCharId = 0;
        foreach (var member in currentRoster.Members)
        {
            var candidate = member.Identity.Session == anchorContext.Session
                ? anchorContext
                : anchorContext.OnlinePeer(member.Identity.Session.Id);
            if (candidate is not null && candidate.Session.Snapshot.Active)
            {
                survivorAnchor = candidate;
                survivorCharId = member.Identity.Character;
                break;
            }
        }
        if (survivorAnchor is null || survivorCharId == 0)
            return;

        var survivorScope = runtime.ResolveMeisterScope(survivorAnchor, survivorCharId);
        byte[]? passedVoteBody = null;
        bool shouldResetSemiRaid = false;
        lock (partyState.SyncRoot)
        {
            if (partyState.MeisterVoteActive && survivorScope.OnlineMembers.Count > 0)
            {
                bool allAgreed = true;
                for (int i = 0; i < survivorScope.OnlineMembers.Count; i++)
                {
                    int slot = Math.Clamp(survivorScope.OnlineMembers[i].PartySlot, 0, 7);
                    if (partyState.MeisterVoteVotes[slot] != 1u)
                    {
                        allAgreed = false;
                        break;
                    }
                }
                if (allAgreed)
                {
                    uint voteType = partyState.MeisterVoteType;
                    uint[] snapshotVotes = (uint[])partyState.MeisterVoteVotes.Clone();
                    partyState.ResetMeisterVoteLocked();
                    passedVoteBody = Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(1u, snapshotVotes);
                    shouldResetSemiRaid = voteType == 1;
                }
            }
        }

        if (passedVoteBody is not null)
        {
            await BroadcastNoticesAsync(survivorScope, survivorAnchor, sequence,
                [(Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode, passedVoteBody)], token);
            if (shouldResetSemiRaid)
                await ResetActiveSemiRaidAsync(survivorScope, survivorAnchor, sequence, partyState, now, token);
        }
    }
}
