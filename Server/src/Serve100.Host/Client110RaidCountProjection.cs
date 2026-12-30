using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// N1434 clears every row before reading the first one. Keep the latest values
// from the two independent settlement systems together, for display only.
internal sealed class Client110RaidCountProjection
{
    private static readonly ConditionalWeakTable<GameSession, Client110RaidCountProjection> Sessions = new();
    private (Guid Owner, long Epoch, ushort Character) _key;
    private LocalRaidRewardCounts? _raids;
    private long _machineWeek;
    private uint _machineUsed;

    public static byte[] Machine(RouteContext context, uint used)
        => Snapshot(context.Session, context.Session.Snapshot.Get<LocalAccountSnapshot>(), null, used);

    public static byte[] Shared(RouteContext context, LocalAccountSnapshot account, LocalRaidRewardCounts counts)
        => Snapshot(context.Session, account, counts, null);

    private static long WeeklyResetTicks(DateTimeOffset now)
    {
        // UTC+8 周四 06:00 刷新
        var shifted = now.ToUniversalTime().AddHours(2);
        int daysSinceThursday = ((int)shifted.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        return shifted.Date.AddDays(-daysSinceThursday).Ticks;
    }

    private static byte[] Snapshot(GameSession session, LocalAccountSnapshot? account, LocalRaidRewardCounts? raids, uint? machine)
    {
        var view = Sessions.GetValue(session, static _ => new());
        var key = (account?.OwnerGuid ?? Guid.Empty, account?.Epoch ?? 0, account?.Selected?.Id ?? (ushort)0);
        long week = WeeklyResetTicks(DateTimeOffset.UtcNow);
        lock (view)
        {
            if (view._key != key)
            {
                view._key = key;
                view._raids = null;
                view._machineWeek = 0;
            }
            if (raids is not null) view._raids = raids;
            if (machine is not null || view._machineWeek != week)
            {
                view._machineWeek = week;
                view._machineUsed = machine ?? 0;
            }
            var all = view._raids;
            return Client110LegionPreBakalPackets.Notice1434RaidCounts([
                (8, 0, view._machineUsed),
                (0, all?.Anton.Daily ?? 0, all?.Anton.Weekly ?? 0),
                (1, all?.Luke.Daily ?? 0, all?.Luke.Weekly ?? 0),
                (2, all?.Fiendwar.Daily ?? 0, all?.Fiendwar.Weekly ?? 0),
                (3, all?.Prey.Daily ?? 0, all?.Prey.Weekly ?? 0),
                (6, all?.Siroco.Daily ?? 0, all?.Siroco.Weekly ?? 0),
                (7, all?.Ozma.Daily ?? 0, all?.Ozma.Weekly ?? 0)
            ]);
        }
    }
}
