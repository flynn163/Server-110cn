using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DNF110.CloudLauncher;

internal sealed record DamageLine(int Rank, string Name, string Total, string Share, string Average,
    double Fraction, Brush Accent, string Summary)
{
    // Indexed by 110 base job, not current rank. Older servers omit the job.
    private static readonly Brush[] Jobs =
    [
        Brushes.IndianRed, Brushes.Orange, Brushes.CornflowerBlue, Brushes.MediumOrchid,
        Brushes.Goldenrod, Brushes.HotPink, Brushes.MediumSlateBlue, Brushes.OrangeRed,
        Brushes.DeepSkyBlue, Brushes.Crimson, Brushes.MediumAquamarine, Brushes.Orchid,
        Brushes.YellowGreen, Brushes.Teal, Brushes.SandyBrown, Brushes.LightSteelBlue,
        Brushes.Turquoise
    ];

    internal static DamageLine From(DpsRow row, int index)
    {
        var share = Math.Clamp(row.Percent, 0m, 100m);
        var color = row.Job is byte job && job < Jobs.Length ? Jobs[job] : Brushes.SlateGray;
        return new(index + 1, row.Name, Format(row.Damage), $"{share:0.0}%", Format(row.Dps),
            (double)(share / 100), color, $"{row.Name}   {share:0.0}%\n累计伤害  {row.Damage:N0}\n平均 DPS  {row.Dps:N0}");
    }

    private static string Format(decimal value) => value switch
    {
        >= 10000000000000000m => $"{value / 10000000000000000m:0.##}京",
        >= 1000000000000m => $"{value / 1000000000000m:0.##}万亿",
        >= 100000000m => $"{value / 100000000m:0.##}亿",
        >= 10000m => $"{value / 10000m:0.##}万",
        _ => $"{value:0}"
    };
}

public partial class DpsWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly WindowInteropHelper window;
    private DpsView? last;
    private IntPtr gameHandle;
    private int offsetX = 24, offsetY = 120;
    private bool dragging;

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr handle, out Bounds rect);
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr handle, ref System.Drawing.Point point);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Bounds rect);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);

    private DpsWindow()
    {
        InitializeComponent();
        window = new WindowInteropHelper(this);
        Closed += (_, _) => lifetime.Cancel();
        SizeChanged += (_, _) => Align();
    }

    internal static void Start(uint pid, Launcher110Settings settings, string ticket)
    {
        Process game;
        try { game = Process.GetProcessById(checked((int)pid)); }
        catch (ArgumentException) { return; }
        var overlay = new DpsWindow();
        _ = overlay.FollowAsync(game, settings, ticket);
    }

    private sealed class RunClock
    {
        private Guid? run;
        private long started;

        public long Elapsed(DpsView view, long now)
        {
            // Accept a later server correction, but never rewind between snapshots of the same run.
            long estimate = now - Math.Max(0, view.ElapsedMs);
            if (run != view.RunId || estimate < started) started = estimate;
            run = view.RunId;
            return Math.Max(250, now - started);
        }
    }

    private async Task FollowAsync(Process game, Launcher110Settings settings, string ticket)
    {
        var stop = lifetime.Token;
        LiveDamage? live = null;
        try
        {
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);
            string status = "等待游戏";
            long nextOpen = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            DpsView? basis = null;
            var clock = new RunClock();
            long nextFetch = 0;
            while (await timer.WaitForNextTickAsync(stop) && !game.HasExited)
            {
                if (!InFront(game.Id)) { HideMeter(); nextFetch = 0; continue; }
                long now = Environment.TickCount64;
                if (live is null && now >= nextOpen)
                {
                    (live, status) = await Task.Run(() => LiveDamage.OpenAsync(game, client, stop), stop);
                    now = Environment.TickCount64;
                    nextOpen = now + 30000;
                }
                if (now >= nextFetch)
                {
                    nextFetch = now + 1000;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    try { basis = await client.ReadDpsAsync(ticket, timeout.Token); }
                    catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Unauthorized) { break; }
                    catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
                    {
                        basis = null;
                    }
                }
                if (stop.IsCancellationRequested || game.HasExited) break;
                if (basis is not { Rows.Length: <= 16 }) { HideMeter(); continue; }
                var sample = live is null || basis.Cleared ? null : await Task.Run(() => live.Sample(basis), stop);
                if (stop.IsCancellationRequested || game.HasExited) break;
                var view = LiveDamage.Combine(basis, sample, clock.Elapsed(basis, Environment.TickCount64));
                string? reason = basis.Cleared ? null : live is null ? status
                    : basis.Members is not { Length: > 0 } || basis.Alive is null ? "缺少战斗数据"
                    : basis.Alive.Length == 0 ? "等待战斗" : sample is null ? "等待读取" : null;
                if (!InFront(game.Id) || view.Rows.Length > 16 || (view.Rows.Length == 0 && reason is null))
                { HideMeter(); continue; }
                Present(view, reason);
                if (!IsVisible) Show();
                Align();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            live?.Dispose();
            game.Dispose();
            if (!stop.IsCancellationRequested) Close();
            lifetime.Dispose();
        }
    }

    private void Present(DpsView view, string? reason = null)
    {
        string status = view.Cleared ? "已通关" : view.Live ? "实时统计" : reason ?? "等待战斗";
        if (Status.Text == status && last?.ElapsedMs == view.ElapsedMs && last.Cleared == view.Cleared
            && last.Live == view.Live && last.Rows.SequenceEqual(view.Rows)) return;
        last = view;
        long seconds = Math.Max(0, view.ElapsedMs) / 1000;
        Elapsed.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        Status.Text = status;
        Ranking.ItemsSource = view.Rows.Select(DamageLine.From).ToArray();
    }

    private bool InFront(int gamePid)
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) return false;
        if (handle == window.Handle) return true;
        GetWindowThreadProcessId(handle, out uint pid);
        if (pid != gamePid) return false;
        gameHandle = handle;
        return true;
    }

    // Use screen pixels for both windows so dragging and following share one coordinate system.
    private void Align(bool rememberDrag = false)
    {
        var origin = new System.Drawing.Point();
        if (dragging || !IsVisible || gameHandle == IntPtr.Zero
            || !GetClientRect(gameHandle, out var game) || game.Right <= 0 || game.Bottom <= 0
            || !ClientToScreen(gameHandle, ref origin) || !GetWindowRect(window.Handle, out var meter)) return;
        if (rememberDrag)
        {
            offsetX = meter.Left - origin.X;
            offsetY = meter.Top - origin.Y;
        }
        int x = origin.X + Math.Clamp(offsetX, 0, Math.Max(0, game.Right - (meter.Right - meter.Left)));
        int y = origin.Y + Math.Clamp(offsetY, 0, Math.Max(0, game.Bottom - (meter.Bottom - meter.Top)));
        const uint noSizeOrZOrderOrActivation = 0x0001 | 0x0004 | 0x0010;
        if (x != meter.Left || y != meter.Top)
            SetWindowPos(window.Handle, IntPtr.Zero, x, y, 0, 0, noSizeOrZOrderOrActivation);
    }

    private void HideMeter()
    {
        if (IsVisible) Hide();
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Toggle(sender, e); return; }
        if (e.LeftButton != MouseButtonState.Pressed) return;
        dragging = true;
        try { DragMove(); }
        finally { dragging = false; }
        Align(rememberDrag: true);
    }

    private void ResizeMeter(object sender, MouseWheelEventArgs e)
    {
        ResizeBy(Math.Sign(e.Delta));
        e.Handled = true;
    }

    private void ResizeBy(int steps) =>
        Zoom.ScaleX = Zoom.ScaleY = Math.Clamp(Math.Round(Zoom.ScaleX + 0.1 * steps, 1), 0.8, 1.5);

    private void Toggle(object sender, RoutedEventArgs e)
    {
        bool folded = Details.Visibility == Visibility.Visible;
        Details.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        Fold.RenderTransformOrigin = new Point(0.5, 0.5);
        Fold.RenderTransform = folded ? new RotateTransform(180) : Transform.Identity;
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    internal static void VerifyPanel()
    {
        LiveDamage.Verify();
        var clock = new RunClock();
        var late = new DpsView(30000, false, [], [new(1, "队员", 2)], [402], Guid.NewGuid());
        var sample = new Dictionary<ushort, decimal> { [1] = 30000 };
        if (LiveDamage.Combine(late, sample, clock.Elapsed(late, 100000)).Rows[0].Dps != 1000
            || clock.Elapsed(late with { ElapsedMs = 35000 }, 101000) != 35000
            || clock.Elapsed(late, 111000) != 45000
            || clock.Elapsed(late with { RunId = Guid.NewGuid(), ElapsedMs = 500 }, 111500) != 500)
            throw new InvalidOperationException("DPS must use the run clock, including before the first kill.");
        var legacy = JsonSerializer.Deserialize<DpsRow>("""{"Name":"测试","Damage":9000000000,"Percent":75,"Dps":4500000000}""")!;
        var panel = new DpsWindow();
        try
        {
            // 单个首领存活时，首击就要有排行。连续采样取累计值，击杀后只保留服务端结果。
            var boss = new DpsView(0, false, [], [new(1, "队员", 2)], [408]);
            var hits = new Dictionary<ushort, decimal> { [1] = 200 };
            panel.Present(LiveDamage.Combine(boss, hits, 250));
            if (panel.Status.Text != "实时统计" || panel.Ranking.Items.Count != 1 || panel.last?.Rows[0].Damage != 200)
                throw new InvalidOperationException("DPS first boss hit missing.");
            hits[1] = 450;
            panel.Present(LiveDamage.Combine(boss, hits, 500));
            if (panel.last?.Rows[0].Damage != 450 || panel.last.Rows[0].Dps != 900)
                throw new InvalidOperationException("DPS accumulated boss hits twice.");
            var killed = boss with { Alive = [], ElapsedMs = 1000, Rows = [new("队员", 500, 100, 500, 2)] };
            panel.Present(LiveDamage.Combine(killed, null, 1000), "等待读取");
            if (panel.Status.Text != "等待读取" || panel.Ranking.Items.Count != 0)
                throw new InvalidOperationException("DPS showed kill-only data as live.");
            panel.Present(LiveDamage.Combine(killed with { Cleared = true }, hits, 1000));
            if (panel.Status.Text != "已通关" || panel.last?.Rows[0].Damage != 500)
                throw new InvalidOperationException("DPS did not reconcile the boss kill.");

            var view = new DpsView(65000, false, [legacy, new("队友", 3000000000, 25, 1500000000, 4)]);
            panel.Present(view);
            var content = (FrameworkElement)panel.Content;
            content.Measure(new Size(400, 600));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();
            var line = (DamageLine)panel.Ranking.Items[0];
            if (line.Total != "90亿" || line.Average != "45亿" || line.Fraction != 0.75 || line.Accent != Brushes.SlateGray
                || panel.Elapsed.Text != "01:05" || panel.Ranking.Items.Count != 2 || panel.Ranking.ActualHeight <= 0)
                throw new InvalidOperationException("DPS legacy formatting failed.");
            panel.Present(view with { Rows = [legacy with { Job = 0 }, view.Rows[1]] });
            var first = (DamageLine)panel.Ranking.Items[0];
            var second = (DamageLine)panel.Ranking.Items[1];
            if (first.Accent == line.Accent || first.Accent == second.Accent || second.Rank != 2)
                throw new InvalidOperationException("DPS job color failed.");
            panel.Present(view with { Cleared = true });
            panel.Toggle(panel, new RoutedEventArgs());
            panel.ResizeBy(1);
            if (panel.Details.Visibility != Visibility.Collapsed || panel.Status.Text != "已通关" || panel.Zoom.ScaleX != 1.1)
                throw new InvalidOperationException("DPS fold or zoom failed.");
        }
        finally { panel.Close(); panel.lifetime.Dispose(); }
    }
}
