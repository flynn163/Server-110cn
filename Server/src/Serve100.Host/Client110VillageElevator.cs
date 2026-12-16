using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// 每个连接只记录已发送的演出。截止时间和清房结果由副本状态持有。
internal sealed class Client110VillageElevator(Guid runId)
{
    internal Guid RunId => runId;
    private bool _introduced;
    private bool _warned;
    private DateTimeOffset? _landingSentAt;
    private bool _exitAnnounced;

    // 重连时本机需重播停梯，旧连接的发送时间不能用于当前的过门请求。
    private sealed record LandingNotice(Guid RunId, DateTimeOffset SentAt);
    private static readonly ConditionalWeakTable<GameSession, LandingNotice> Landings = new();

    internal static DateTimeOffset LandingSentAt(GameSession session, Guid runId) =>
        Landings.TryGetValue(session, out var notice) && notice.RunId == runId ? notice.SentAt : DateTimeOffset.MaxValue;

    internal bool Due(LocalVillageElevator elevator, DateTimeOffset now)
    {
        if (_landingSentAt.HasValue) return !_exitAnnounced && elevator.OpenExitAt(now, _landingSentAt) != 0;
        return !_introduced || elevator.LandingAt(now) != 0 || !_warned && now >= elevator.Deadline.AddSeconds(-13);
    }

    internal async ValueTask ProjectAsync(RouteContext context, LocalDungeonState run, DateTimeOffset now, CancellationToken token)
    {
        if (run.RunId != runId || run.Phase != LocalDungeonPhase.Ready || run.Scene?.MapId != 16408
            || run.VillageElevator is not { } elevator || !Due(elevator, now)) return;

        ValueTask Send(ushort opcode, byte[] body) => Client110DungeonModule.SendNoticeAsync(context, opcode, 0, body, token);
        byte landing = elevator.LandingAt(now);
        if (landing != 0)
        {
            bool right = landing == LocalVillageElevator.Right;
            if (_landingSentAt is null)
            {
                await Send(Client110DungeonPackets.VillageElevatorNoticeOpcode, Client110DungeonPackets.VillageElevatorN254(landing));
                _landingSentAt = now;
                Landings.AddOrUpdate(context.Session, new(runId, now));
                await Send(12, Client110DungeonPackets.SystemMessageN12(right
                    ? "已清除全部怪物，请等待电梯停稳。"
                    : "电梯坠落！落地并清除全部怪物后才能离开。"));
                await context.RecordResultAsync("Client110VillageElevatorLanding", JsonSerializer.Serialize(new
                {
                    run.RunId, elevator.Deadline, elevator.ClearedAt, Landing = landing, Map = right ? 16414 : 16404
                }));
                return;
            }

            string text = right ? "右侧出口已开启  →" : "←  左侧出口已开启";
            await Send(12, Client110DungeonPackets.SystemMessageN12(text));
            await Send(LocalServerNoticePackets.Opcode, LocalServerNoticePackets.TimedMessage110(text));
            _exitAnnounced = true;
            await context.RecordResultAsync("Client110VillageElevatorExitOpened", JsonSerializer.Serialize(new
            {
                run.RunId, elevator.ClearedAt, LandingSentAt = _landingSentAt, Exit = landing, Map = right ? 16414 : 16404
            }));
            return;
        }

        if (!_introduced)
        {
            await Send(12, Client110DungeonPackets.SystemMessageN12(
                $"电梯限时{LocalVillageElevator.LimitSeconds}秒。停稳并清除全部怪物后，限时内清怪走右侧，超时走左侧。"));
            _introduced = true;
        }
        // 原生警报持续 3 秒，随后显示 Count9 倒计时。重连时跳过已错过的倒计时。
        if (now >= elevator.Deadline.AddSeconds(-13))
        {
            if (now < elevator.Deadline.AddSeconds(-12))
                await Send(Client110DungeonPackets.VillageElevatorNoticeOpcode, Client110DungeonPackets.VillageElevatorWarningN254());
            _warned = true;
        }
    }
}
