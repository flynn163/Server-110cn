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
    private sealed partial class LegionCommandHandler
    {
        private uint ComputeOperSelectDeadlineUnix(uint limitSeconds)
            => Client110LegionPreBakalModule.ComputeOperSelectDeadlineUnix(runtime.Clock, limitSeconds);

        private async ValueTask<RouteResult> HandleIspinsOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2046(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110IspinsOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT
                {
                    short targetTier = ResolveIspinsOperTier(req.OperIndex, state.IspinsOperCards);
                    short wireCardId = ResolveIspinsOperCardId(req.OperIndex, targetTier, state.IspinsOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.Ispins.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.IspinsSelectedCardId;
                    }
                    else
                    {
                        state.IspinsSelectedOper = targetTier;
                        state.IspinsSelectedCardId = wireCardId;
                        // DNF.exe 0x1411ceeb6 实证：确认选卡后切为 contentState=2 (IN_PROGRESS)，客户端才解锁“进入地下城”发 C2044。
                        state.IspinsState = LegionContentStateInProgress;
                        state.IspinsSubState = Math.Max(state.IspinsSubState, 1u);
                        state.IspinsPhaseIndex = Math.Clamp(state.IspinsPhaseIndex, 0, 3);
                        state.IspinsStartedAtUtc ??= runtime.Clock();
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperSelectDeadlineUnix = 0;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        if (state.IspinsDragonStates[state.IspinsPhaseIndex] == 0)
                            state.IspinsDragonStates[state.IspinsPhaseIndex] = 1;
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_REROLL
                {
                    state.IspinsUsedReroll++;
                    state.IspinsState = LegionContentStateWaitOperSelect;
                    state.IspinsSelectedOper = -1;
                    state.IspinsSelectedCardId = -1;
                    state.RollIspinsOperCards();
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                    state.IspinsOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.IspinsSelectedOper >= 0 && state.IspinsSelectedCardId > 0)
                    {
                        selected = state.IspinsSelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.IspinsState != LegionContentStateIdle)
                            state.IspinsState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                        state.IspinsOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue);
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110IspinsOperRejected", $"oper={req.OperIndex}");
            }

            // DNF.exe 0x1411dff37 / 0x1411dfd3b 实证：打开/刷新选牌（action != 2）必须先同步 N2263(contentState=6 + 最新卡池) 再发 ACK2046(isLocked=0)。
            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))], token);
            }

            byte[] ack2046Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2046(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    ack2046Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                    packet.Sequence,
                    ack2046Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.IspinsOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2264(selected, result: 1)),
                    (Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110IspinsOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110IspinsOperSelected", $"action={req.Action}; oper={selected}");
        }

        private async ValueTask<RouteResult> HandleCloisterOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2079(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110CloisterOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT (0..3 或真实 PVF 卡片 ID 1..9，含超越难度 9)
                {
                    short targetTier = ResolveCloisterOperTier(req.OperIndex, state.CloisterOperCards);
                    short wireCardId = ResolveCloisterOperCardId(req.OperIndex, targetTier, state.CloisterOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.DimensionCloister.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.CloisterSelectedCardId;
                    }
                    else
                    {
                        state.CloisterSelectedOper = targetTier;
                        state.CloisterSelectedCardId = wireCardId;
                        state.CloisterState = LegionContentStateInProgress;
                        state.CloisterSubState = Math.Max(state.CloisterSubState, 1u);
                        state.CloisterPhaseIndex = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        state.CloisterStartedAtUtc ??= runtime.Clock();
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperSelectDeadlineUnix = 0;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_OR_RESET (变更记忆，写入 N2322+0x69 与 ACK2079+0x11)
                {
                    state.CloisterUsedReroll++;
                    state.CloisterState = LegionContentStateWaitOperSelect;
                    state.CloisterSelectedOper = -1;
                    state.CloisterSelectedCardId = -1;
                    state.RollCloisterOperCards();
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                    state.CloisterOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.CloisterSelectedOper >= 0 && state.CloisterSelectedCardId > 0)
                    {
                        selected = state.CloisterSelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.CloisterState != LegionContentStateIdle)
                            state.CloisterState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                        state.CloisterOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = state.CloisterUsedReroll;
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110CloisterOperRejected", $"oper={req.OperIndex}");
            }

            // DNF.exe 0x140e50977..0x140e5099a 实证：打开/刷新选牌（action != 2）先同步 N2322(contentState=6 + 最新卡池) 再全队广播 ACK2079(isLocked=0)。
            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))], token);
            }

            byte[] ack2079Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2079(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    ack2079Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                    packet.Sequence,
                    ack2079Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.DimensionCloisterOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2323(selected, result: 1)),
                    (Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110CloisterOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110CloisterOperSelected", $"action={req.Action}; oper={selected}");
        }

        private async ValueTask<RouteResult> HandleDuskyOperSelectAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2142(packet.Body);
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110DuskyOperRejected", "Only party leader may select operation");
            }

            var state = scope.AuthoritativeState;
            short selected;
            byte isLocked = 0;
            uint uiDeadlineUnix = 0;
            ushort rerollCount = 0;
            bool rejected = false;
            bool broadcastAck = false;

            lock (state.SyncRoot)
            {
                if (req.Action == 2) // CONFIRM_SELECT (0..3 或真实 PVF 卡片 ID 1..30，含因果毁灭 15/16/17)
                {
                    short targetTier = ResolveDuskyOperTier(req.OperIndex, state.DuskyOperCards);
                    short wireCardId = ResolveDuskyOperCardId(req.OperIndex, targetTier, state.DuskyOperCards);
                    if (runtime.StrictGates
                        && runtime.Catalog.DuskyIsland.TryGetOperationTier(targetTier, out var tier)
                        && scope.OnlineMembers.Any(m => LocalFarmingDungeonRules.Fame(m.Character) < tier.RequiredFame))
                    {
                        rejected = true;
                        selected = state.DuskySelectedCardId;
                    }
                    else
                    {
                        int phaseIdx = Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                        short wireParam = ResolveDuskyOperParam(wireCardId, targetTier, state.DuskyOperCards);
                        state.DuskySelectedOper = targetTier;
                        state.DuskySelectedCardId = wireCardId;
                        state.DuskyStageSelectedCards[phaseIdx] = (wireCardId, wireParam);
                        for (int k = phaseIdx + 1; k < 3; k++)
                        {
                            if (state.DuskyBossStates[k] < 2)
                                state.DuskyStageSelectedCards[k] = default;
                        }
                        state.DuskyState = LegionContentStateInProgress;
                        state.DuskySubState = Math.Max(state.DuskySubState, 1u);
                        state.DuskyPhaseIndex = phaseIdx;
                        state.DuskyStartedAtUtc ??= runtime.Clock();
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperSelectDeadlineUnix = 0;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        selected = wireCardId;
                        isLocked = 1;
                        broadcastAck = true;
                    }
                }
                else if (req.Action == 4) // REFRESH_OR_RESET (重新选择，写入 N2468+0x77 与 ACK2142+0x11)
                {
                    int phaseIdx = Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                    state.DuskyUsedReroll++;
                    state.DuskyState = LegionContentStateWaitOperSelect;
                    state.DuskySelectedOper = -1;
                    state.DuskySelectedCardId = -1;
                    if (state.DuskyBossStates[phaseIdx] < 2)
                        state.DuskyStageSelectedCards[phaseIdx] = default;
                    state.RollDuskyOperCards(phaseIdx);
                    selected = -1;
                    uiDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                    state.DuskyOperSelectDeadlineUnix = uiDeadlineUnix;
                    broadcastAck = true;
                }
                else // OPEN_OR_QUERY (action == 1)
                {
                    if (state.DuskySelectedOper >= 0 && state.DuskySelectedCardId > 0)
                    {
                        selected = state.DuskySelectedCardId;
                        isLocked = 1;
                    }
                    else
                    {
                        if (state.DuskyState != LegionContentStateIdle)
                            state.DuskyState = LegionContentStateWaitOperSelect;
                        selected = -1;
                        isLocked = 0;
                        uiDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                        state.DuskyOperSelectDeadlineUnix = uiDeadlineUnix;
                        broadcastAck = true;
                    }
                }
                rerollCount = state.DuskyUsedReroll;
            }

            if (rejected)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                return new("Client110DuskyOperRejected", $"oper={req.OperIndex}");
            }

            if (req.Action != 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, BuildNotice2468(state, runtime.Catalog))], token);
            }

            byte[] ack2142Wire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                Client110LegionPreBakalPackets.Ack2142(req.Action, selected, isLocked, uiTimerOrCount: uiDeadlineUnix, field11: rerollCount));
            if (broadcastAck)
            {
                await BroadcastAckToPartyAsync(
                    scope,
                    context,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    ack2142Wire,
                    token,
                    onlyInLobby: req.Action != 2);
            }
            else
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                    packet.Sequence,
                    ack2142Wire,
                    token);
            }

            if (req.Action == 2)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                [
                    (Client110LegionPreBakalPackets.DuskyIslandOperationNoticeOpcode, Client110LegionPreBakalPackets.Notice2469(selected, result: 1)),
                    (Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, BuildNotice2468(state, runtime.Catalog))
                ], token);
            }

            await context.RecordResultAsync("Client110DuskyOperSelect", $"action={req.Action}; oper={selected}; deadline={uiDeadlineUnix}; reroll={rerollCount}; members={scope.OnlineMembers.Count}");
            return new("Client110DuskyOperSelected", $"action={req.Action}; oper={selected}");
        }

        private static short ResolveCloisterOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            return requested switch
            {
                >= 0 and <= 3 => requested,
                4 => 1,
                >= 5 and <= 8 => 2,
                9 => 3,
                _ => 0
            };
        }

        private static short ResolveCloisterOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 9)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }

        private static short ResolveDuskyOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            return requested switch
            {
                >= 0 and <= 3 => requested,
                4 or >= 18 and <= 21 => 0,
                5 or 6 or 11 or 12 or 22 or 23 or 28 or 29 => 1,
                >= 7 and <= 10 or 13 or >= 24 and <= 27 or 30 => 2,
                >= 15 and <= 17 => 3,
                _ => 0
            };
        }

        private static short ResolveDuskyOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 30)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }

        private static short ResolveDuskyOperParam(short cardId, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == cardId)
                    return currentCards[i].OperParam;
            }
            for (int pool = 0; pool < DuskyOperationPools.Length; pool++)
            {
                var candidates = DuskyOperationPools[pool];
                for (int j = 0; j < candidates.Length; j++)
                {
                    if (candidates[j].OperIndex == cardId)
                        return candidates[j].OperParam;
                }
            }
            if (cardId is >= 15 and <= 17)
                return 0;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperParam;
        }

        private static short ResolveIspinsOperTier(short requested, (short OperIndex, short OperParam)[] currentCards)
        {
            for (short i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return i;
            }
            // 兼容客户端或单元测试传槽位索引 (0/1/2) 或 stolenlandispins.etc 卡片 index (1..3=>池0, 4..7=>池1, 8..11=>池2)
            return requested switch
            {
                >= 0 and <= 2 => requested,
                3 => 0,
                >= 4 and <= 7 => 1,
                >= 8 and <= 11 => 2,
                _ => 0
            };
        }

        private static short ResolveIspinsOperCardId(short requested, short resolvedTier, (short OperIndex, short OperParam)[] currentCards)
        {
            // 110CN ACK2046 (0x1411cfdb0) 与 N2264 (0x1411dbdd0) 必须原样回传真实卡片 ID，不能压成 0..2 档位索引。
            for (int i = 0; i < currentCards.Length; i++)
            {
                if (currentCards[i].OperIndex == requested)
                    return requested;
            }
            if (requested is >= 1 and <= 11)
                return requested;
            int safeTier = Math.Clamp((int)resolvedTier, 0, currentCards.Length - 1);
            return currentCards[safeTier].OperIndex;
        }
    }
}
