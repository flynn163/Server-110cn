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
    private sealed class OwnedHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint charId = ResolveCharacterId(context);
            if (charId == 0)
            {
                if (packet.Opcode is not (Client110AdvancedDungeonPackets.MeisterSetBoardingOpcode
                    or Client110AdvancedDungeonPackets.MeisterRidableHpOpcode
                    or Client110AdvancedDungeonPackets.MeisterHackingOpcode
                    or Client110AdvancedDungeonPackets.MeisterPhase1SkipOpcode
                    or Client110AdvancedDungeonPackets.SemiRaidVoteOpcode
                    or Client110AdvancedDungeonPackets.DcodPickupAttributeOpcode
                    or Client110AdvancedDungeonPackets.DcodUseAttributeOpcode))
                {
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        BuildStartFailureAck(packet.Opcode, 4), token);
                }
                return new("Client110AdvancedDungeonRejected", "No selected character");
            }

            var (dungeon, fame, kind) = packet.Opcode switch
            {
                Client110AdvancedDungeonPackets.MeisterStartOpcode => (MeisterPhase1DungeonId, MeisterMinFame, ActiveKind.Meister),
                Client110AdvancedDungeonPackets.DcodStartOpcode => (DcodDungeonId, DcodMinFame, ActiveKind.Dcod),
                Client110AdvancedDungeonPackets.NoblesseSemiStartOpcode => (NoblesseSemiDungeonId, NoblesseSemiMinFame, ActiveKind.NoblesseSemi),
                Client110AdvancedDungeonPackets.WhiteCloudValleyStartOpcode => (WhiteCloudValleyDungeonId, WhiteCloudValleyMinFame, ActiveKind.WhiteCloudValley),
                Client110AdvancedDungeonPackets.SolidarisStartOpcode => (SolidarisDungeonId, SolidarisMinFame, ActiveKind.Solidaris),
                Client110AdvancedDungeonPackets.GaeBolgStartOpcode => (GaeBolgStageDungeonIds[0], GaeBolgRequiredFame, ActiveKind.GaeBolg),
                _ => (0u, 0u, ActiveKind.None)
            };
            if (kind == ActiveKind.None)
                return await HandleSelectedAsync(packet, context, charId, null, token);

            // Reserve before even the first asynchronous quota read. No monitor is held
            // over storage or network I/O. A duplicate must not replace the live timer.
            var snapshot = context.Session.Snapshot;
            var scope = runtime.ResolveMeisterScope(context, charId) with
            {
                AdmissionOwner = snapshot.Get<LocalAccountSnapshot>() is { Selected: { } selected } account
                    && selected.Id == charId && LocalEntryRules.Owns(account, context.Session.Id)
                    ? new(account.Account, account.OwnerGuid, account.Epoch, selected.Id,
                        snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0) : null,
                AdmissionDungeon = dungeon, AdmissionFame = fame, AdmissionAttempt = Guid.NewGuid()
            };
            bool reserved = false;
            if ((scope.AdmissionOwner is not null || snapshot.Get<LocalAssetsSnapshot>() is null)
                && IsAdvancedManagedRosterCurrent(runtime, scope, context))
            {
                lock (scope.State.SyncRoot)
                {
                    if (!scope.State.StartInFlight && scope.State.StartCountdownCts is null
                        && !(runtime.StartCountdownMs > 0 && scope.State.Active == kind))
                    {
                        scope.State.StartInFlight = true;
                        reserved = true;
                    }
                }
            }
            if (!reserved)
            {
                await SendReplyAsync(context, packet.Opcode, packet.Sequence, BuildStartFailureAck(packet.Opcode, 4), token);
                return new("Client110AdvancedStartRejected", "Already starting or party changed");
            }
            try { return await HandleSelectedAsync(packet, context, charId, scope, token); }
            finally { lock (scope.State.SyncRoot) scope.State.StartInFlight = false; }
        }

        private async ValueTask<RouteResult> HandleSelectedAsync(WirePacket packet, RouteContext context, uint charId,
            MeisterScope? start, CancellationToken token)
        {
            var state = runtime.GetOrCreate(charId);
            uint now = runtime.NowUnix();

            switch (packet.Opcode)
            {
                // ---------------- 1. 机械七战神实验室 ----------------
                case Client110AdvancedDungeonPackets.MeisterStartOpcode:
                {
                    var scope = start!;
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        MeisterPhase1DungeonId, "机械七战神实验室", MeisterMinFame, token))
                        return new("Client110MeisterStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var meisterTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.MeisterLaboratory, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(scope, context, packet, runtime,
                        "meister", "机械七战神实验室", 30,
                        meisterTickets.OptionalTickets, meisterTickets.FreeFatigueTickets, token,
                        priorityTickets: meisterTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110MeisterStartRejected", "Entry fatigue/ticket unavailable");
                    var meisterState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = scope.AdmissionAttempt;
                    byte[] info1;
                    byte[]? info2 = null;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.CancelStartCountdownLocked();
                        meisterState.Active = ActiveKind.Meister;
                        meisterState.ActiveStartToken = runToken;
                        meisterState.MeisterPhase = 0;
                        meisterState.MeisterState = useCountdown ? 1 : 2;
                        meisterState.MeisterSecurityLevel = 0;
                        meisterState.MeisterRidableHp = 100;
                        meisterState.MeisterPhase1Completed = false;
                        meisterState.MeisterPhase1Exited = false;
                        meisterState.MeisterPhase2RewardGranted = false;
                        meisterState.MeisterStartedAtUnix = now;
                        meisterState.MeisterRound++;
                        Array.Fill(meisterState.MeisterBoarding, -1);
                        Array.Fill(meisterState.MeisterMemberRoles, 4);
                        Array.Clear(meisterState.MeisterPartProgress);
                        meisterState.MeisterClearedGrids.Clear();
                        meisterState.MeisterBossGrids.Clear();
                        meisterState.MeisterEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (IsEnhancedMeisterTicket(ct.ConsumedTicketId))
                                meisterState.MeisterEnhancedMembers.Add(ct.CharacterId);
                        }
                        meisterState.ResetMeisterVoteLocked();
                        info1 = BuildMeisterInfo(meisterState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, MeisterPhase1DungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Meister, MeisterPhase1DungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                            (s, t) => BuildMeisterInfo(s, stateOverride: 2, t),
                            (s, t) => { s.MeisterState = 2; s.MeisterStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110MeisterStarted", useCountdown ? $"Meister phase 1 countdown={runtime.StartCountdownMs}ms" : "Meister phase 1 started");
                }

                case Client110AdvancedDungeonPackets.MeisterSetBoardingOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1987(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[] info;
                    lock (meisterState.SyncRoot)
                    {
                        for (int i = 0; i < Math.Min(8, req.BoardingSlots.Length); i++)
                            meisterState.MeisterBoarding[i] = req.BoardingSlots[i];
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    // 客户端无 ACK 1987 handler，直接向全队推送 N2181 同步最新乘员状态
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    return new("Client110MeisterBoardingUpdated", "Boarding updated");
                }

                case Client110AdvancedDungeonPackets.MeisterChangeRoleOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1988(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    int slot = Math.Clamp(scope.SenderSlot, 0, 3);
                    byte[] info;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterMemberRoles[slot] = (int)req.RoleOrSlot;
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    return new("Client110MeisterRoleChanged", $"slot={slot},role={req.RoleOrSlot}");
                }

                case Client110AdvancedDungeonPackets.MeisterRidableHpOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1989(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[]? info = null;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterRidableHp = Math.Clamp(req.RemainHpPercent, 0, 100);
                        if (req.RemainHpPercent <= 0
                            && meisterState.Active == ActiveKind.Meister
                            && meisterState.MeisterPhase == 0)
                        {
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterState = 3;
                            info = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        }
                    }
                    if (info is not null)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)], token);
                    }
                    return new("Client110MeisterRidableHpSynced", $"hp={req.RemainHpPercent}");
                }

                case Client110AdvancedDungeonPackets.MeisterAttackedInterceptorOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    int remainHp;
                    lock (meisterState.SyncRoot)
                    {
                        meisterState.MeisterRidableHp = Math.Max(0, meisterState.MeisterRidableHp - 10);
                        remainHp = meisterState.MeisterRidableHp;
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    return new("Client110MeisterInterceptorHit", $"hp={remainHp}");
                }

                case Client110AdvancedDungeonPackets.MeisterHackingOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2036(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    byte[] info;
                    uint securityLevel;
                    uint alertState = req.IsSuccess == 0 ? 1u : 0u;
                    lock (meisterState.SyncRoot)
                    {
                        if (req.IsSuccess == 0 && meisterState.MeisterSecurityLevel < 3)
                            meisterState.MeisterSecurityLevel++;
                        securityLevel = meisterState.MeisterSecurityLevel;
                        info = BuildMeisterInfo(meisterState, null, now);
                    }
                    // 客户端无 ACK 2036 handler，直接向全队推送电脑状态与总状态
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.MeisterComputerInfoNoticeOpcode,
                            Client110AdvancedDungeonPackets.N2248MeisterComputerInfo(req.IsSuccess, securityLevel, 0, alertState)),
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)
                    ], token);
                    return new("Client110MeisterHackingHandled", $"success={req.IsSuccess}");
                }

                case Client110AdvancedDungeonPackets.MeisterPhase1SkipOpcode:
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = scope.State;
                    // C2062 also originates in the native vehicle scene without a normal
                    // LocalDungeonState. Its state edge belongs to the shared challenge.
                    if (context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id == MeisterPhase2DungeonId)
                        return new("Client110MeisterSkipIgnored", "Already inside phase 2");
                    byte[] finishPhase1, info;
                    bool firstSkip;
                    ulong round;
                    lock (meisterState.SyncRoot)
                    {
                        if (meisterState.Active != ActiveKind.Meister || meisterState.MeisterState != 2
                            || meisterState.MeisterPhase is not (0 or 1))
                            return new("Client110MeisterSkipIgnored", "No active Meister challenge");
                        firstSkip = meisterState.MeisterPhase == 0;
                        round = meisterState.MeisterRound;
                        // Native 15e55a0 compares state before running the phase-0 cleanup.
                        // A direct (phase=1,state=2) repeats state 2 and leaves the vehicle UI alive.
                        finishPhase1 = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        meisterState.MeisterPhase = 1;
                        meisterState.MeisterState = 2;
                        meisterState.MeisterPhase1Completed = true;
                        if (firstSkip)
                        {
                            meisterState.MeisterSecurityLevel = 0;
                            meisterState.MeisterPhase2RewardGranted = false;
                        }
                        info = BuildMeisterInfo(meisterState, stateOverride: 2, now);
                    }
                    // 严禁在此处调用 sharedMeister.CloseAsync(sessionId)：
                    // 1) CloseAsync 走 playerReturn=false -> DepartOrdinaryAsync，会把队长单人踢出队伍与共享副本，
                    //    绕过 ProjectAsync 不下发回城包，并把队友留在 400001561 中；
                    // 2) 客户端收到 N2181(0,3) 后会拉起过场动画 0x642，约 3 秒后（播完/按 ESC）发 C1645(1)，
                    //    届时保持完整的 400001561 共享副本上下文由 C1645 统一走 sharedReturn(C42) 全队不拆队回城并推送 N2181(1,2)。
                    // Cleanup is synchronous in N2181. Neither C1989 nor C72 is guaranteed;
                    // publish the phase-2 entrance immediately after the cleanup notification.
                    // A retry repairs only its requester, never rewinds a teammate already in P2.
                    bool CanDeliverToPeer(GameSession peerSession)
                    {
                        lock (meisterState.SyncRoot)
                        {
                            return meisterState.MeisterRound == round && meisterState.Active == ActiveKind.Meister
                                && meisterState.MeisterPhase == 1 && meisterState.MeisterState == 2
                                && peerSession.Snapshot.Get<LocalDungeonState>()?.Definition?.Id != MeisterPhase2DungeonId;
                        }
                    }

                    var recipients = scope.OnlineMembers.Where(member =>
                        (firstSkip || member.Peer.Session == context.Session)
                        && member.Peer.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id != MeisterPhase2DungeonId).ToList();
                    await BroadcastNoticesAsync(scope with { OnlineMembers = recipients }, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, finishPhase1),
                        (Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, info)
                    ], token, peerDeliveryGuard: CanDeliverToPeer);
                    return new("Client110MeisterPhase1Skipped", "Skipped to phase 2 (400001392)");
                }

                // ---------------- 2. 毁坏的寂静城 ----------------
                case Client110AdvancedDungeonPackets.DcodStartOpcode:
                {
                    var scope = start!;
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        DcodDungeonId, "毁坏的寂静城", DcodMinFame, token))
                        return new("Client110DcodStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var dcodTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.DestroyedCastleOfDead, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(scope, context, packet, runtime,
                        "dcod", "毁坏的寂静城", 30,
                        dcodTickets.OptionalTickets, dcodTickets.FreeFatigueTickets, token,
                        priorityTickets: dcodTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110DcodStartRejected", "Entry fatigue/ticket unavailable");
                    var dcodState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = scope.AdmissionAttempt;
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x141402f54..0x141402f95 实证：enterDeadlineTs 实为退图/团灭「恢复时间」惩罚截止 Unix 秒，正常作战必须为 0
                    lock (dcodState.SyncRoot)
                    {
                        dcodState.CancelStartCountdownLocked();
                        dcodState.Active = ActiveKind.Dcod;
                        dcodState.ActiveStartToken = runToken;
                        dcodState.DcodState = useCountdown ? 1 : 2;
                        dcodState.DcodStartedAtUnix = now;
                        dcodState.DcodDifficulty = partyDiff;
                        dcodState.DcodRewardGranted = false;
                        dcodState.DcodEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (IsEnhancedDcodTicket(ct.ConsumedTicketId))
                                dcodState.DcodEnhancedMembers.Add(ct.CharacterId);
                        }
                        Array.Clear(dcodState.DcodAttributes);
                        info1 = Client110AdvancedDungeonPackets.N2192DcodInfo(1, 0, 0, useCountdown ? countdownSec : 1800u, 0, 0, dcodState.DcodAttributes);
                        if (!useCountdown)
                            info2 = Client110AdvancedDungeonPackets.N2192DcodInfo(2, 0, 0, 1800, 0, 0, dcodState.DcodAttributes);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, DcodDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Dcod, DcodDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode,
                            (s, _) => Client110AdvancedDungeonPackets.N2192DcodInfo(2, 0, 0, 1800, 0, 0, s.DcodAttributes),
                            (s, t) => { s.DcodState = 2; s.DcodStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110DcodStarted", useCountdown ? $"Destroyed Castle of Dead countdown={runtime.StartCountdownMs}ms" : "Destroyed Castle of Dead started");
                }

                case Client110AdvancedDungeonPackets.DcodPickupAttributeOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2008(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var dcodState = scope.State;
                    byte[] info;
                    lock (dcodState.SyncRoot)
                    {
                        int slot = (int)(req.AttributeId % 5u);
                        dcodState.DcodAttributes[slot] = (byte)Math.Min(255, dcodState.DcodAttributes[slot] + 1);
                        uint remain = ComputeRemainingSeconds(dcodState.DcodStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(dcodState.DcodState, 0, 0, remain, req.Param, 0, dcodState.DcodAttributes);
                    }
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                    return new("Client110DcodAttributePicked", $"attr={req.AttributeId}");
                }

                case Client110AdvancedDungeonPackets.DcodUseAttributeOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2009(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var dcodState = scope.State;
                    byte[] info;
                    lock (dcodState.SyncRoot)
                    {
                        if (req.SlotIndex < dcodState.DcodAttributes.Length && dcodState.DcodAttributes[req.SlotIndex] > 0)
                            dcodState.DcodAttributes[req.SlotIndex]--;
                        uint remain = ComputeRemainingSeconds(dcodState.DcodStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2192DcodInfo(dcodState.DcodState, 0, 0, remain, 0, 0, dcodState.DcodAttributes);
                    }
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.DcodInfoNoticeOpcode, info)], token);
                    return new("Client110DcodAttributeUsed", $"slot={req.SlotIndex}");
                }

                // ---------------- 3. 贵族机要：暮色 ----------------
                case Client110AdvancedDungeonPackets.NoblesseSemiStartOpcode:
                {
                    var scope = start!;
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        NoblesseSemiDungeonId, "贵族机要：暮色", NoblesseSemiMinFame, token))
                        return new("Client110NoblesseSemiStartRejected", "Fame or weekly quota unavailable");
                    var semiState = scope.State;
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var semiTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.NoblesseCodeSemiRaid, partyDiff);
                    var (chargedOk, chargedTickets) = await TryChargeAdvancedEntryWithTicketsAsync(
                        scope, context, packet, runtime, "noblesse-semi", "贵族机要：暮色", 30,
                        semiTickets.OptionalTickets, semiTickets.FreeFatigueTickets, token,
                        priorityTickets: semiTickets.EnhancedTickets);
                    if (!chargedOk)
                        return new("Client110NoblesseSemiStartRejected", "Entry fatigue/ticket unavailable");

                    bool usedEnhanced = chargedTickets.Any(t =>
                        Client110EndgameEntryCostHelper.IsEnhancedNoblesseSemiTicket(t.ConsumedTicketId));
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = scope.AdmissionAttempt;
                    byte[] info1;
                    byte[]? info2 = null;
                    lock (semiState.SyncRoot)
                    {
                        semiState.CancelStartCountdownLocked();
                        semiState.Active = ActiveKind.NoblesseSemi;
                        semiState.ActiveStartToken = runToken;
                        semiState.NoblesseSemiState = useCountdown ? 1 : 2;
                        semiState.NoblesseSemiStartedAtUnix = now;
                        semiState.NoblesseSemiDifficulty = partyDiff;
                        semiState.NoblesseSemiUsedEnhancedTicket = usedEnhanced;
                        semiState.NoblesseSemiEnhancedMembers.Clear();
                        foreach (var ct in chargedTickets)
                        {
                            if (Client110EndgameEntryCostHelper.IsEnhancedNoblesseSemiTicket(ct.ConsumedTicketId))
                                semiState.NoblesseSemiEnhancedMembers.Add(ct.CharacterId);
                        }
                        semiState.NoblesseSemiEnteredDungeon = false;
                        semiState.NoblesseSemiRewardGranted = false;
                        semiState.NoblesseSemiVoltScriptedKill = false;
                        semiState.NoblesseSemiRunCounter++;
                        semiState.NoblesseSemiNodes.Clear();
                        semiState.NoblesseSemiNodes.AddRange(
                            CharacterState.BuildNoblesseSemiNodes(unchecked(now ^ (scope.StateKey * 2654435761u) ^ semiState.NoblesseSemiRunCounter)));
                        info1 = BuildNoblesseSemiInfo(semiState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildNoblesseSemiInfo(semiState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, NoblesseSemiDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.NoblesseSemi, NoblesseSemiDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode,
                            (s, t) => BuildNoblesseSemiInfo(s, stateOverride: 2, t),
                            (s, t) => { s.NoblesseSemiState = 2; s.NoblesseSemiStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110NoblesseSemiStarted", $"Noblesse Code Twilight started (enhanced={usedEnhanced})");
                }

                // ---------------- 4. 白云溪谷 ----------------
                case Client110AdvancedDungeonPackets.WhiteCloudValleyStartOpcode:
                {
                    var scope = start!;
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        WhiteCloudValleyDungeonId, "白云溪谷", WhiteCloudValleyMinFame, token))
                        return new("Client110WcvStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var wcvTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.WhiteCloudValley, partyDiff);
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "white-cloud-valley", "白云溪谷", 30,
                        wcvTickets.OptionalTickets,
                        wcvTickets.FreeFatigueTickets, token))
                        return new("Client110WcvStartRejected", "Entry fatigue/ticket unavailable");
                    var wcvState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = scope.AdmissionAttempt;
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x1459845c5..0x1459845ff 实证：enterDeadlineTs 为恢复惩罚截止时间，正常作战必须为 0
                    lock (wcvState.SyncRoot)
                    {
                        wcvState.CancelStartCountdownLocked();
                        wcvState.Active = ActiveKind.WhiteCloudValley;
                        wcvState.ActiveStartToken = runToken;
                        wcvState.WcvState = useCountdown ? 1 : 2;
                        wcvState.WcvStartedAtUnix = now;
                        wcvState.WcvDifficulty = (sbyte)partyDiff;
                        wcvState.WcvProgressScore = 0;
                        wcvState.WcvMissionProgress = 0;
                        wcvState.WcvMissionCompleted = false;
                        wcvState.WcvRewardGranted = false;
                        var missionDef = WcvMissionDefs[(int)(unchecked(now ^ scope.StateKey) % 4u)];
                        wcvState.WcvMissionNo = missionDef.MissionNo;
                        wcvState.WcvMissionTarget = missionDef.TargetCount;
                        info1 = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(1, 0, 0, useCountdown ? countdownSec : 1800u, 0, 0, 0, difficulty: wcvState.WcvDifficulty);
                        if (!useCountdown)
                            info2 = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(2, 0, 0, 1800, 0, 0, 0, difficulty: wcvState.WcvDifficulty);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, WhiteCloudValleyDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.WhiteCloudValley, WhiteCloudValleyDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode,
                            (s, _) => Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(2, 0, 0, 1800, 0, 0, 0, difficulty: s.WcvDifficulty),
                            (s, t) => { s.WcvState = 2; s.WcvStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110WcvStarted", useCountdown ? $"White Cloud Valley countdown={runtime.StartCountdownMs}ms" : "White Cloud Valley started");
                }

                case Client110AdvancedDungeonPackets.WhiteCloudValleyDieMonsterOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2130(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var wcvState = scope.State;
                    byte[] info;
                    byte[] mission;
                    uint score;
                    lock (wcvState.SyncRoot)
                    {
                        uint kills = 0;
                        foreach (var e in req.Entries)
                            kills += e.KillCount;
                        uint maxScore = ResolveWcvMaxScore(wcvState.WcvDifficulty);
                        wcvState.WcvMissionProgress += kills;
                        bool justCompleted = !wcvState.WcvMissionCompleted && wcvState.WcvMissionProgress >= wcvState.WcvMissionTarget;
                        if (justCompleted)
                            wcvState.WcvMissionCompleted = true;
                        uint delta = kills * 10u + (justCompleted ? 50u : 0u);
                        wcvState.WcvProgressScore = Math.Min(maxScore, wcvState.WcvProgressScore + delta);
                        score = wcvState.WcvProgressScore;
                        uint remain = ComputeRemainingSeconds(wcvState.WcvStartedAtUnix, now, 1800u);
                        info = Client110AdvancedDungeonPackets.N2422WhiteCloudValleyInfo(
                            wcvState.WcvState, 0, 0, remain, wcvState.WcvProgressScore, 0, 0,
                            progressGauge: wcvState.WcvProgressScore, difficulty: wcvState.WcvDifficulty);
                        uint mState = wcvState.WcvMissionCompleted ? 2u : 1u;
                        Client110WcvMissionRewardSlot slot0 = wcvState.WcvMissionCompleted
                            ? new Client110WcvMissionRewardSlot(1, SeonThinMistItemId, 5u)
                            : default;
                        mission = Client110AdvancedDungeonPackets.N2423WhiteCloudValleyMission(
                            missionNo: wcvState.WcvMissionNo,
                            missionState: mState,
                            currentProgress: Math.Min(wcvState.WcvMissionProgress, wcvState.WcvMissionTarget),
                            slot0: slot0);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                    [
                        (Client110AdvancedDungeonPackets.WhiteCloudValleyInfoNoticeOpcode, info),
                        (Client110AdvancedDungeonPackets.WhiteCloudValleyMissionNoticeOpcode, mission)
                    ], token);
                    return new("Client110WcvKillReported", $"score={score}");
                }

                // ---------------- 5. 索利达里斯 ----------------
                case Client110AdvancedDungeonPackets.SolidarisStartOpcode:
                {
                    var scope = start!;
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        SolidarisDungeonId, "索利达里斯", SolidarisMinFame, token))
                        return new("Client110SolidarisStartRejected", "Fame or weekly quota unavailable");
                    byte partyDiff = ResolvePartyDifficulty(scope);
                    var solTickets = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(
                        Client110HigherDungeonKind.Solidaris, partyDiff);
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "solidaris", "索利达里斯", 30,
                        solTickets.OptionalTickets,
                        solTickets.FreeFatigueTickets, token))
                        return new("Client110SolidarisStartRejected", "Entry fatigue/ticket unavailable");
                    var solState = scope.State;
                    bool useCountdown = runtime.StartCountdownMs > 0;
                    uint countdownSec = useCountdown ? (uint)Math.Max(1, (runtime.StartCountdownMs + 999) / 1000) : 0u;
                    Guid runToken = scope.AdmissionAttempt;
                    byte[] info1;
                    byte[]? info2 = null;
                    // DNF.exe 0x140e702de..0x140e7032f 实证：enterDeadlineTs 为恢复惩罚截止时间，正常作战必须为 0
                    lock (solState.SyncRoot)
                    {
                        solState.CancelStartCountdownLocked();
                        solState.Active = ActiveKind.Solidaris;
                        solState.ActiveStartToken = runToken;
                        solState.SolidarisState = useCountdown ? 1 : 2;
                        solState.SolidarisStartedAtUnix = now;
                        solState.SolidarisDifficulty = partyDiff;
                        solState.SolidarisCurrentX = 0;
                        solState.SolidarisCurrentY = 0;
                        solState.SolidarisRewardGranted = false;
                        solState.SolidarisNodes.Clear();
                        solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(partyDiff));
                        Array.Clear(solState.SolidarisBuffLevels);
                        info1 = BuildSolidarisInfoLocked(solState, stateOverride: 1, now, remainTimeOverride: useCountdown ? countdownSec : null);
                        if (!useCountdown)
                            info2 = BuildSolidarisInfoLocked(solState, stateOverride: 2, now);
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, SolidarisDungeonId, isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    if (useCountdown)
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info1)], token);
                        ScheduleAdvancedStartCountdown(
                            scope, context, runToken, ActiveKind.Solidaris, SolidarisDungeonId, partyDiff,
                            Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode,
                            (s, t) => BuildSolidarisInfoLocked(s, stateOverride: 2, t),
                            (s, t) => { s.SolidarisState = 2; s.SolidarisStartedAtUnix = t; },
                            runtime);
                    }
                    else
                    {
                        await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [
                            (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info1),
                            (Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info2!)
                        ], token);
                    }
                    return new("Client110SolidarisStarted", useCountdown ? $"Solidaris countdown={runtime.StartCountdownMs}ms" : "Solidaris started");
                }

                case Client110AdvancedDungeonPackets.SolidarisUseBuffOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2132(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var solState = scope.State;
                    byte[] info;
                    lock (solState.SyncRoot)
                    {
                        // PVF solidaris.cos [max buff level] 3：单槽飞空艇 Buff 上限 3 级
                        if (req.BuffIndex < solState.SolidarisBuffLevels.Length && solState.SolidarisBuffLevels[req.BuffIndex] < 3u)
                            solState.SolidarisBuffLevels[req.BuffIndex]++;
                        if (solState.SolidarisNodes.Count == 0)
                            solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(solState.SolidarisDifficulty));
                        info = BuildSolidarisInfoLocked(solState, null, now);
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110AdvancedDungeonPackets.Ack2132Success(req.BuffIndex), token);
                    await BroadcastNoticesAsync(scope, context, packet.Sequence,
                        [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, info)], token);
                    return new("Client110SolidarisBuffUsed", $"buff={req.BuffIndex}");
                }

                // ---------------- 5b. 未知之森 (ch87) ----------------
                case Client110AdvancedDungeonPackets.UnknownForestStartOpcode:
                    return await HandleUnknownForestStartAsync(packet, context, charId, runtime, now, token);

                // ---------------- 6. 代号：盖波加 (ch88) ----------------
                case Client110AdvancedDungeonPackets.GaeBolgStartOpcode:
                {
                    var scope = start!;
                    if (FindGaeBolgFameFailure(scope) is { } failed)
                    {
                        await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                            BuildStartFailureAck(packet.Opcode, 4, failed.PartySlot), token);
                        return await AnnounceGaeBolgFameFailureAsync(context, packet.Sequence, failed.PartySlot, token);
                    }
                    if (!await CheckStartFameAndWeeklyQuotaAsync(scope, context, packet, runtime,
                        GaeBolgStageDungeonIds[0], "代号：盖波加", 0, token))
                        return new("Client110GaeBolgStartRejected", "Weekly quota unavailable");
                    if (!await TryChargeAdvancedEntryAsync(scope, context, packet, runtime, "gaebolg", "代号：盖波加", 30,
                        default, default, token))
                        return new("Client110GaeBolgStartRejected", "Entry fatigue unavailable");
                    var gbState = scope.State;
                    lock (gbState.SyncRoot)
                    {
                        gbState.ResetGaeBolgLocked();
                        gbState.Active = ActiveKind.GaeBolg;
                        gbState.GaeBolgStage = 0;
                        // DNF.exe 0xa93650 -> 0xa958f0 / 0xa8f556 实证：state=6 + currentDifficulty=4 自动拉起 C2098(action=1) 难度选择弹窗
                        gbState.GaeBolgState = 6;
                        gbState.GaeBolgSubState = 0;
                        gbState.GaeBolgDifficulty = GaeBolgUnselectedDifficulty;
                        gbState.GaeBolgStartedAtUnix = now;
                    }
                    await RecordWeeklyUsageAndRefreshAsync(scope, context, packet.Sequence, runtime, GaeBolgStageDungeonIds[0], isRewardClear: false, token);
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, Client110AdvancedDungeonPackets.AckEmptySuccess(), token);
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgStarted", "CodeName GaeBolg stage 0 awaiting difficulty selection");
                }

                case Client110AdvancedDungeonPackets.GaeBolgDifficultySelectOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2098(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = scope.State;
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    int activeStageIdx = currentRun is { Phase: LocalDungeonPhase.Ready, Definition: { } curDef }
                        ? Array.IndexOf(GaeBolgStageDungeonIds, curDef.Id)
                        : -1;

                    byte[] ack;
                    bool shouldBroadcastInfo = true;
                    uint chosenDifficulty;
                    int effectiveStage;
                    lock (gbState.SyncRoot)
                    {
                        if (req.Action == 2 && gbState.GaeBolgStage < 0)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = activeStageIdx >= 0 ? activeStageIdx : 0;
                            gbState.GaeBolgState = activeStageIdx >= 0 ? 2 : 6;
                            gbState.GaeBolgStartedAtUnix = now;
                        }

                        bool inElevatorReselect = activeStageIdx is >= 0 and <= GaeBolgLastReselectableStage;
                        int targetStage = inElevatorReselect
                            ? Math.Min(activeStageIdx + 1, 3)
                            : Math.Clamp(gbState.GaeBolgStage, 0, 3);
                        effectiveStage = inElevatorReselect ? activeStageIdx : targetStage;

                        if (req.Action == 2)
                        {
                            // DNF.exe 0xa9cef0 / 0xa94a40 实证：action=2 仅确认保存所选难度、刷新安全装置并关闭难度窗 (isConfirmed=1)；
                            // 绝不在此提前强制切图，电梯跨区推进由玩家选完支援卡后踩传送光柱触发 C2061 执行。
                            uint fallbackDiff = gbState.GaeBolgDifficulty < GaeBolgUnselectedDifficulty ? gbState.GaeBolgDifficulty : 0u;
                            uint previousDiff = gbState.GaeBolgDifficulty;
                            chosenDifficulty = req.Value is >= 0 and <= 3 ? (uint)req.Value : fallbackDiff;

                            bool changesDifficulty = chosenDifficulty != previousDiff;
                            bool initialSelection = activeStageIdx < 0 && gbState.GaeBolgState == 6;
                            if (activeStageIdx > GaeBolgLastReselectableStage
                                || (changesDifficulty && !initialSelection
                                    && (!inElevatorReselect || gbState.GaeBolgRetryCount >= GaeBolgMaxDifficultyReselectCount)))
                            {
                                ack = Client110LegionPreBakalPackets.WrapClass1AckFailure(4);
                                shouldBroadcastInfo = false;
                            }
                            else
                            {
                                if (inElevatorReselect && changesDifficulty && previousDiff < GaeBolgUnselectedDifficulty)
                                    gbState.GaeBolgRetryCount++;

                                gbState.Active = ActiveKind.GaeBolg;
                                gbState.GaeBolgDifficulty = chosenDifficulty;
                                gbState.GaeBolgState = 2;
                                gbState.GaeBolgSubState = 0;
                                if (gbState.GaeBolgStartedAtUnix == 0)
                                    gbState.GaeBolgStartedAtUnix = now;
                                if (gbState.GaeBolgStageDiffs[targetStage] != chosenDifficulty
                                    || gbState.GaeBolgSecurityDevices12[targetStage * 3] < 0)
                                {
                                    gbState.GaeBolgStageDiffs[targetStage] = chosenDifficulty;
                                    AssignGaeBolgStageSecurityDevicesLocked(gbState, targetStage, chosenDifficulty, now ^ charId);
                                }
                                ack = Client110AdvancedDungeonPackets.Ack2098Success(
                                    req.Action, (short)effectiveStage, (short)chosenDifficulty, isConfirmed: 1);
                            }
                        }
                        else
                        {
                            // action=1 (初始开窗) / action=4 (电梯变更开窗) / action=3 (高亮预览)：
                            // 脱壳 DNF.exe 0xa9cef0..0xa9cfc8 实证：isConfirmed=0 保持弹窗打开，paramB(+13)=30 写入 [mgr+0x44] 倒计时秒数。
                            chosenDifficulty = req.Value is >= 0 and <= 3 ? (uint)req.Value : gbState.GaeBolgDifficulty;
                            bool reselectBlocked = req.Action == 4
                                && (gbState.GaeBolgRetryCount >= GaeBolgMaxDifficultyReselectCount || activeStageIdx > GaeBolgLastReselectableStage);
                            ack = Client110AdvancedDungeonPackets.Ack2098Success(
                                req.Action,
                                (short)effectiveStage,
                                (short)(chosenDifficulty < GaeBolgUnselectedDifficulty ? chosenDifficulty : 0u),
                                isConfirmed: reselectBlocked ? (byte)1 : (byte)0,
                                paramA: 0,
                                paramB: reselectBlocked ? 0u : GaeBolgSelectionTimerSec);
                        }
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, ack, token);
                    if (!shouldBroadcastInfo)
                        return new("Client110GaeBolgDifficultyRejected", $"action={req.Action},stage={effectiveStage},diff={chosenDifficulty}");
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgDifficultySelected",
                        $"action={req.Action},stage={effectiveStage},diff={chosenDifficulty}");
                }

                case Client110AdvancedDungeonPackets.GaeBolgAdviceSelectOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC2099(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = scope.State;
                    int partySlot = Math.Clamp(scope.SenderSlot, 0, 3);
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    int activeStageIdx = currentRun is { Phase: LocalDungeonPhase.Ready, Definition: { } curDef }
                        ? Array.IndexOf(GaeBolgStageDungeonIds, curDef.Id)
                        : -1;

                    byte[] ack;
                    int slot;
                    uint selectedIdx;
                    uint chosenCardId = 0;
                    lock (gbState.SyncRoot)
                    {
                        if (gbState.GaeBolgStage < 0)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = activeStageIdx >= 0 ? activeStageIdx : 0;
                            gbState.GaeBolgState = 2;
                            gbState.GaeBolgDifficulty = 0;
                            gbState.GaeBolgStartedAtUnix = now;
                        }

                        slot = activeStageIdx is >= 0 and <= 2
                            ? activeStageIdx
                            : Math.Clamp(gbState.GaeBolgStage, 0, 2);
                        EnsureGaeBolgAdviceCandidatesLocked(gbState, partySlot, slot, now ^ charId ^ (uint)(slot * 997 + partySlot * 31));
                        int candBase = partySlot * 3;
                        ReadOnlySpan<uint> memberCandidates = gbState.GaeBolgAdviceCandidates.AsSpan(candBase, 3);

                        // DNF.exe 0xa9d010 -> 0xa94d40/0xa94400 实证：
                        // action=1 打开支援列表 (flag=0, paramB=30s 倒计时)
                        // action=2 切换高亮预选卡 (flag=0, paramB=30s，不落库不关窗)
                        // action=3 点击确认提交支援卡 (flag=1, paramB=0，落库至 memberAdviceIds[partySlot][slot] 并关窗激活支援效果)
                        if (req.Action == 3)
                        {
                            selectedIdx = req.Value is >= 0 and < 3 ? (uint)req.Value : gbState.GaeBolgAdviceHighlightedIndices[partySlot];
                            gbState.GaeBolgAdviceHighlightedIndices[partySlot] = selectedIdx;
                            chosenCardId = memberCandidates[(int)selectedIdx];
                            gbState.GaeBolgMemberAdviceIds12[partySlot * 3 + slot] = (int)chosenCardId;
                            ack = Client110AdvancedDungeonPackets.Ack2099Success(
                                req.Action,
                                memberCandidates,
                                selectedIdx,
                                flag: 1,
                                paramA: 0,
                                paramB: 0);
                        }
                        else
                        {
                            selectedIdx = req.Action == 2 && req.Value is >= 0 and < 3
                                ? (uint)req.Value
                                : (req.Action == 1 ? 0u : gbState.GaeBolgAdviceHighlightedIndices[partySlot]);
                            gbState.GaeBolgAdviceHighlightedIndices[partySlot] = selectedIdx;
                            ack = Client110AdvancedDungeonPackets.Ack2099Success(
                                req.Action,
                                memberCandidates,
                                selectedIdx,
                                flag: 0,
                                paramA: 0,
                                paramB: GaeBolgSelectionTimerSec);
                        }
                    }
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence, ack, token);
                    await BroadcastGaeBolgInfoAsync(scope, context, packet.Sequence, gbState, now, token);
                    return new("Client110GaeBolgAdviceSelected",
                        $"action={req.Action},partySlot={partySlot},slot={slot},idx={selectedIdx},card={chosenCardId}");
                }

                // ---------------- 7. 共用半团本投票 ----------------
                case Client110AdvancedDungeonPackets.SemiRaidVoteOpcode:
                {
                    var req = Client110AdvancedDungeonPackets.ReadC1991(packet.Body);
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    var voteState = scope.State;

                    if (scope.OnlineMembers.Count < 2)
                    {
                        uint voteResult = req.Agree != 0 ? 1u : 2u; // 1=通过, 2=拒绝
                        uint[] memberVotes = [voteResult, 0, 0, 0, 0, 0, 0, 0];
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode, packet.Sequence,
                            Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(voteResult, memberVotes), token);

                        // 若同意放弃投票 (voteType == 1 && agree == 1)，立即执行半团本重置
                        if (req.Agree != 0 && req.VoteType == 1)
                            await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, voteState, now, token);

                        return new("Client110SemiRaidVoteProcessed", $"agree={req.Agree},type={req.VoteType}");
                    }

                    int slot = Math.Clamp(scope.SenderSlot, 0, 7);
                    uint memberVote = req.Agree != 0 ? 1u : 2u;
                    var notices = new List<(ushort Opcode, byte[] Body)>(2);
                    bool shouldReset = false;

                    lock (voteState.SyncRoot)
                    {
                        bool startedNow = !voteState.MeisterVoteActive || voteState.MeisterVoteType != req.VoteType;
                        if (startedNow)
                        {
                            voteState.ResetMeisterVoteLocked();
                            voteState.MeisterVoteActive = true;
                            voteState.MeisterVoteType = req.VoteType;
                        }

                        voteState.MeisterVoteVotes[slot] = memberVote;
                        uint[] snapshotVotes = (uint[])voteState.MeisterVoteVotes.Clone();

                        if (req.Agree == 0)
                        {
                            voteState.ResetMeisterVoteLocked();
                            notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(2u, snapshotVotes)));
                        }
                        else
                        {
                            bool allAgreed = true;
                            for (int i = 0; i < scope.OnlineMembers.Count; i++)
                            {
                                int memberSlot = Math.Clamp(scope.OnlineMembers[i].PartySlot, 0, 7);
                                if (voteState.MeisterVoteVotes[memberSlot] != 1u)
                                {
                                    allAgreed = false;
                                    break;
                                }
                            }

                            if (allAgreed)
                            {
                                uint passedVoteType = voteState.MeisterVoteType;
                                voteState.ResetMeisterVoteLocked();
                                notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(1u, snapshotVotes)));
                                shouldReset = passedVoteType == 1;
                            }
                            else
                            {
                                if (startedNow)
                                {
                                    notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteStartNoticeOpcode,
                                        Client110AdvancedDungeonPackets.N2182SemiRaidVoteStart(req.VoteType)));
                                }
                                notices.Add((Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2183SemiRaidVoteResult(0u, snapshotVotes)));
                            }
                        }
                    }

                    await BroadcastNoticesAsync(scope, context, packet.Sequence, notices, token);
                    if (shouldReset)
                        await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, voteState, now, token);

                    return new("Client110SemiRaidVoteProcessed", $"agree={req.Agree},type={req.VoteType},slot={slot}");
                }

                default:
                    throw new ProtocolException($"Unsupported Client110AdvancedDungeon opcode {packet.Opcode}");
            }
        }
    }
}
