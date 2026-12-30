namespace Serve100.Host;

// One owner: FoundationService's existing 100 ms stop-file poll. No per-session state.
internal sealed class ServiceWatchWindow(long startMs, long gcPauseMs, long tcpDrops, long udpErrors)
{
    internal readonly record struct Report(long WindowMs, int LongGaps, long MaxGapMs, long SinceGapMs,
        long GcPauseMs, long TcpDrops, long UdpErrors);

    private long _start = startMs, _previous = startMs, _maxGap, _maxGapEnd;
    private long _gc = gcPauseMs, _tcp = tcpDrops, _udp = udpErrors;
    private int _longGaps;

    internal Report? Sample(long now, long totalGcPauseMs, long totalTcpDrops, long totalUdpErrors)
    {
        long gap = now - _previous;
        _previous = now;
        if (gap >= 350) _longGaps++;
        if (gap > _maxGap)
        {
            _maxGap = gap;
            _maxGapEnd = now;
        }
        if (now - _start < 5000) return null;

        // Process-wide GC and relay deltas cover the entire window, not just the longest gap.
        Report? report = null;
        if (_longGaps > 0 || totalTcpDrops > _tcp || totalUdpErrors > _udp)
            report = new Report(now - _start, _longGaps, _maxGap, now - _maxGapEnd,
                totalGcPauseMs - _gc, totalTcpDrops - _tcp, totalUdpErrors - _udp);

        _start = now;
        _maxGap = 0;
        _longGaps = 0;
        _gc = totalGcPauseMs;
        _tcp = totalTcpDrops;
        _udp = totalUdpErrors;
        return report;
    }
}
