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
    private static uint ComputeOperSelectDeadlineUnix(Func<DateTimeOffset> clock, uint limitSeconds)
        => checked((uint)Math.Max(0L, clock().ToUnixTimeSeconds() + limitSeconds));

    private static bool TryConsumeNextPhaseOperPromptLocked(
        CharacterContentState state,
        int channelType,
        Guid sessionId,
        RuntimeState runtime,
        out ushort operOpcode,
        out byte[]? operAckWire)
    {
        uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
        if (channelType == runtime.Catalog.Ispins.ChannelType)
        {
            if (state.IspinsState == LegionContentStateWaitOperSelect
                && state.IspinsOperPromptArmed
                && state.IspinsSelectedOper < 0
                && state.IspinsOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.IspinsOperSelectDeadlineUnix <= nowUnix)
                    state.IspinsOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, IspinsSelectLimitSeconds);
                ushort reroll = (ushort)Math.Clamp(state.IspinsUsedReroll, (short)0, short.MaxValue);
                operOpcode = Client110LegionPreBakalPackets.IspinsOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2046(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.IspinsOperSelectDeadlineUnix,
                        field11: reroll));
                return true;
            }
        }
        else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
        {
            if (state.CloisterState == LegionContentStateWaitOperSelect
                && state.CloisterOperPromptArmed
                && state.CloisterSelectedOper < 0
                && state.CloisterOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.CloisterOperSelectDeadlineUnix <= nowUnix)
                    state.CloisterOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, CloisterSelectLimitSeconds);
                operOpcode = Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2079(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.CloisterOperSelectDeadlineUnix,
                        field11: state.CloisterUsedReroll));
                return true;
            }
        }
        else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
        {
            if (state.DuskyState == LegionContentStateWaitOperSelect
                && state.DuskyOperPromptArmed
                && state.DuskySelectedOper < 0
                && state.DuskyOperPromptDeliveredSessions.Add(sessionId))
            {
                if (state.DuskyOperSelectDeadlineUnix <= nowUnix)
                    state.DuskyOperSelectDeadlineUnix = ComputeOperSelectDeadlineUnix(runtime.Clock, DuskySelectLimitSeconds);
                operOpcode = Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode;
                operAckWire = Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2142(
                        action: 1,
                        selectedOperIndex: -1,
                        isLocked: 0,
                        uiTimerOrCount: state.DuskyOperSelectDeadlineUnix,
                        field11: state.DuskyUsedReroll));
                return true;
            }
        }

        operOpcode = 0;
        operAckWire = null;
        return false;
    }
}
