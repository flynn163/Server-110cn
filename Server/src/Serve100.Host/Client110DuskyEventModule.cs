using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class Client110DuskyEventModule(IFrameHandler inner) : IFrameHandler
{
    private const ushort Id = Client110DuskyEvent.Id;

    public static byte[] Notice(byte state)
    {
        var writer = new PacketWriter(57).U8(4);
        for (ushort row = 0; row < 4; row++)
            writer.U16(row).U16((ushort)((state >> row) & 1)).U16(0)
                .U16((ushort)(Client110DuskyEvent.Available(state, row) ? 1 : 0)).U16(0).U16(0).U16(0);
        return writer.Bytes();
    }

    public static int ReadRow(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (8 or 12 or 16) || BinaryPrimitives.ReadInt32LittleEndian(body) != Id
            || body[8..].IndexOfAnyExcept((byte)0) >= 0) return -1;
        int row = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
        return (uint)row < 4 ? row : -1;
    }

    public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        if (packet.Class != 1 || packet.Opcode is not (680 or 681) || packet.Body.Length < 4
            || BinaryPrimitives.ReadInt32LittleEndian(packet.Body) != Id)
            return inner.HandleAsync(packet, context, token);
        return LocalSessionProjectionGate.RunAsync(context, token, async () =>
        {
            int row = ReadRow(packet.Body);
            bool refresh = packet.Opcode == 681;
            var character = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            string reason = "Rejected";
            if (row >= 0 && character != null)
            {
                var effect = await context.Session.SubmitAsync(new Dusky2666Reward(character.Id, row, refresh), token);
                if (effect.Outcome is Dusky2666Result result) reason = result.Status;
            }
            bool ok = reason is "Saved" or "Refresh";
            byte[] ack = refresh
                ? ok ? Client110AttendanceEventPackets.EventSpecialReward681Accepted45(Id, [row])
                     : Client110AttendanceEventPackets.EventSpecialReward681Rejected47(Id)
                : ok ? Client110FestivalItemsPackets.EventRewardAccepted45(Id, [row])
                     : Client110FestivalItemsPackets.EventRewardRejected7(Id);
            await Client110FestivalItemsModule.SendAckAsync(context, packet.Opcode, packet.Sequence, ack, token);
            if (ok && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} current && current.Id == character?.Id)
            {
                await Client110FestivalItemsModule.SendNoticeAsync(context, 2339, packet.Sequence, Notice(current.Gameplay.Dusky2666), token);
                if (!refresh)
                {
                    var alarm = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
                    if (alarm.Outcome is LocalMailAlarmOutcome { Plan: {} plan })
                    {
                        if (plan.Count is {} count)
                            await Client110FestivalItemsModule.SendNoticeAsync(context, 99, packet.Sequence, LocalMailPackets.AlarmCount(count), token);
                        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
                    }
                }
            }
            return new RouteResult("Dusky2666", reason);
        });
    }
}
