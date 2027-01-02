using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DNF100.CloudLauncher;
using Microsoft.Win32;

namespace DNF110.CloudLauncher;

public partial class MainWindow : Window
{
    private readonly RememberedCredentialStore credentials;
    private readonly string settingsPath;
    private Launcher110Settings settings;
    private bool busy;
    private JarWindow? jarWindow;
    private void JarButton_Click(object sender, RoutedEventArgs e)
    {
        if (jarWindow is null)
        {
            SetStatus("请先通过本登录器进入游戏，再按 ~ 打开冒险助手。","WarnBrush");
            return;
        }
        jarWindow.Present();
    }
    private CancellationTokenSource? operationCts;
    private CancellationTokenSource? exitWatchCts;
    private TclsSharedMemoryLauncher.LaunchHandle? activeLaunchHandle;

    public MainWindow() : this(Launcher110Settings.SettingsPath, Launcher110Settings.CredentialPath) { }

    private MainWindow(string settingsPath, string credentialPath)
    {
        this.settingsPath = settingsPath;
        credentials = new(credentialPath);
        settings = Launcher110Settings.LoadFrom(settingsPath);
        InitializeComponent();
        LauncherVersionText.Text = "DNF110 v" + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

        AccountInput.Text = settings.RememberAccount ? settings.Account : "";
        RememberAccountCheck.IsChecked = settings.RememberAccount;
        RememberPasswordCheck.IsChecked = settings.RememberPassword;
        AutoUpdateCheck.IsChecked = settings.AutoCheckUpdates;
        CloseAfterLaunchCheck.IsChecked = settings.CloseAfterLaunch;
        ShowDpsCheck.IsChecked = settings.ShowDps;
        RestoreRememberedPassword();

        RefreshServerDisplay();
        RefreshClientStatus();

        Loaded += async (_, _) => await InitializeOnStartupAsync();
        Closing += (_, _) =>
        {
            SaveUiSettings();
            exitWatchCts?.Cancel();
            exitWatchCts?.Dispose();
            exitWatchCts = null;
            activeLaunchHandle?.Dispose();
            activeLaunchHandle = null;
        };
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && busy && CancelButton.Visibility == Visibility.Visible)
            operationCts?.Cancel();
    }

    private void AccountInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!busy && PasswordInput is not null)
            RestoreRememberedPassword();
    }

    private void RememberAccount_Click(object sender, RoutedEventArgs e)
    {
        if (RememberAccountCheck.IsChecked == true) return;
        RememberPasswordCheck.IsChecked = false;
        try { credentials.Clear(); } catch { }
    }

    private void RememberPassword_Click(object sender, RoutedEventArgs e)
    {
        if (RememberPasswordCheck.IsChecked == true)
        {
            RememberAccountCheck.IsChecked = true;
            return;
        }
        try { credentials.Clear(); } catch { }
    }

    private void RestoreRememberedPassword()
    {
        PasswordInput.Clear();
        if (RememberPasswordCheck.IsChecked != true || string.IsNullOrWhiteSpace(AccountInput.Text) || string.IsNullOrWhiteSpace(settings.ServerUrl))
            return;
        string? saved = credentials.TryRead(settings.ServerUrl, AccountInput.Text.Trim());
        if (!string.IsNullOrEmpty(saved))
            PasswordInput.Password = saved;
    }

    private void SaveUiSettings()
    {
        bool rememberAcc = RememberAccountCheck.IsChecked == true;
        bool rememberPwd = RememberPasswordCheck.IsChecked == true;
        var next = settings with
        {
            Account = rememberAcc ? AccountInput.Text.Trim() : "",
            RememberAccount = rememberAcc,
            RememberPassword = rememberPwd,
            AutoCheckUpdates = AutoUpdateCheck.IsChecked == true,
            CloseAfterLaunch = CloseAfterLaunchCheck.IsChecked == true,
            ShowDps = ShowDpsCheck.IsChecked == true
        };
        // A temporary profile may disable remembering. Only an explicit checkbox click forgets a saved login.
        if (next == settings && File.Exists(settingsPath)) return;
        next.SaveTo(settingsPath);
        settings = next;
    }

    private void RefreshServerDisplay()
    {
        if (string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            ServerText.Text = "未配置服务器";
            ServerText.ToolTip = "点击上方“设置”配置服务器地址";
            return;
        }

        ServerText.Text = Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var uri)
            ? uri.Authority
            : settings.ServerUrl;
        ServerText.ToolTip = string.IsNullOrEmpty(settings.CertificateSha256)
            ? settings.ServerUrl
            : $"{settings.ServerUrl}\n证书指纹：{settings.CertificateSha256}";
    }

    private Client110Preparation.ClientStatus RefreshClientStatus()
    {
        ClientPathText.Text = string.IsNullOrWhiteSpace(settings.ClientDirectory)
            ? "请选择 DNF.exe 所在目录"
            : settings.ClientDirectory;
        ClientPathText.ToolTip = settings.ClientDirectory;

        var status = Client110Preparation.Inspect(settings.ClientDirectory);
        ClientSummaryText.Text = status.Summary;
        ClientDot.Fill = status.IsReady
            ? (Brush)FindResource("SuccessBrush")
            : status.DirectoryExists
                ? (Brush)FindResource("WarnBrush")
                : (Brush)FindResource("MutedBrush");

        if (!status.DirectoryExists)
        {
            ClientDetailText.Text = "点击右侧“选择”指向 110CN 客户端目录（需含 DNF.exe 与 Script.pvf）。";
        }
        else if (!status.HasDnfExe || !status.HasScriptPvf)
        {
            ClientDetailText.Text = "请确认已将分发的 DNF.exe、Script.pvf 与 sk.dat 覆盖到所选客户端根目录。";
        }
        else if (status.PresentAceComponents.Length > 0)
        {
            ClientDetailText.Text = "检测到残留 ACE 组件（" + string.Join("、", status.PresentAceComponents) + "），点击下方按钮可无损备份并移出（不会触碰 DNF.exe）。";
        }
        else
        {
            ClientDetailText.Text = status.HasAceBackup
                ? "检测通过：DNF.exe 与 Script.pvf 已就绪，ACE 已移出备份（可随时还原）。"
                : "检测通过：DNF.exe 与 Script.pvf 已就绪，未检测到 ACE 残留。";
        }

        bool showAceActions = status.DirectoryExists && (status.PresentAceComponents.Length > 0 || status.HasAceBackup);
        AceActionPanel.Visibility = showAceActions ? Visibility.Visible : Visibility.Collapsed;
        RemoveAceButton.Visibility = status.PresentAceComponents.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreAceButton.Visibility = status.HasAceBackup ? Visibility.Visible : Visibility.Collapsed;
        RemoveAceButton.IsEnabled = !busy && status.PresentAceComponents.Length > 0;
        RestoreAceButton.IsEnabled = !busy && status.HasAceBackup;
        return status;
    }

    private void SetBusy(bool value, bool allowCancel = false)
    {
        busy = value;
        StartButton.IsEnabled = !value;
        RegisterButton.IsEnabled = !value;
        CheckServerButton.IsEnabled = !value;
        SettingsButton.IsEnabled = !value;
        BrowseButton.IsEnabled = !value;
        UpdateButton.IsEnabled = !value;
        AccountInput.IsEnabled = !value;
        PasswordInput.IsEnabled = !value;
        RememberAccountCheck.IsEnabled = !value;
        RememberPasswordCheck.IsEnabled = !value;
        AutoUpdateCheck.IsEnabled = !value;
        CloseAfterLaunchCheck.IsEnabled = !value;
        ShowDpsCheck.IsEnabled = !value;

        ProgressBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        ProgressBar.IsIndeterminate = value;
        CancelButton.Visibility = value && allowCancel ? Visibility.Visible : Visibility.Collapsed;

        if (!value)
            RefreshClientStatus();
        else
        {
            RemoveAceButton.IsEnabled = false;
            RestoreAceButton.IsEnabled = false;
        }
    }

    private void SetStatus(string text, string brushKey = "TextBrush")
    {
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(brushKey);
    }

    private async Task<bool> ProbeServerSilentlyAsync()
    {
        if (string.IsNullOrWhiteSpace(settings.ServerUrl))
            return false;
        try
        {
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);
            var info = await client.GetInfoAsync();
            UpdateServerDot(info);
            return true;
        }
        catch
        {
            ServerDot.Fill = (Brush)FindResource("DangerBrush");
            return false;
        }
    }

    private async Task InitializeOnStartupAsync()
    {
        if (Cloud110Client.HasPendingUpdate(settings.ClientDirectory))
        {
            await RunAsync(async ct =>
            {
                SetStatus("正在恢复上次未完成的更新…", "MutedBrush");
                using var lease = await Task.Run(() => Cloud110Client.RecoverAndLock(settings.ClientDirectory), ct);
                return "已处理上次更新记录。";
            });
            if (Cloud110Client.HasPendingUpdate(settings.ClientDirectory)) return;
        }
        bool reachable = await ProbeServerSilentlyAsync();
        if (!reachable || AutoUpdateCheck.IsChecked != true)
            return;
        if (Directory.Exists(settings.ClientDirectory))
        {
            int cleaned = TclsSharedMemoryLauncher.CleanupZombieClients(settings.ClientDirectory);
            if (cleaned > 0)
                SetStatus($"已自动清理 {cleaned} 个退出后残留的 DNF.exe 后台进程。", "MutedBrush");
            if (TclsSharedMemoryLauncher.IsClientRunning(settings.ClientDirectory))
            {
                SetStatus("检测到 DNF.exe 正在运行，已跳过启动自动更新；关闭游戏后可点击“检查更新”。", "WarnBrush");
                return;
            }
        }
        await RunClientUpdateAsync();
    }

    private Progress<UpdateProgress> CreateUpdateProgress() => new(p =>
    {
        StatusText.Text = p.Message;
        StatusText.Foreground = (Brush)FindResource("TextBrush");
        if (p.Percent is double pct)
        {
            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = Math.Clamp(pct, 0, 100);
        }
        else
        {
            ProgressBar.IsIndeterminate = true;
        }
        CancelButton.Visibility = p.CanCancel ? Visibility.Visible : Visibility.Collapsed;
    });

    private async Task RunClientUpdateAsync()
    {
        await RunAsync(async ct =>
        {
            var progress = CreateUpdateProgress();
            SetStatus("正在检查客户端与 PVF 更新…", "MutedBrush");
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);
            if (await client.TryUpdateLauncherAsync(settings.ClientDirectory, progress, ct))
            {
                Application.Current.Shutdown();
                return "正在重启登录器";
            }
            if (!Directory.Exists(settings.ClientDirectory)) return "登录器已是最新，请先选择游戏目录。";
            return await client.CheckAndApplyUpdatesAsync(settings.ClientDirectory, progress, ct);
        }, allowCancel: true);
    }

    private void UpdateServerDot(Server110Info info)
    {
        ServerDot.Fill = info.AdapterReady
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("WarnBrush");
    }

    private readonly record struct UiResult(string Message, string BrushKey = "SuccessBrush")
    {
        public static implicit operator UiResult(string message) => new(message);
    }

    private async Task RunAsync(Func<CancellationToken, Task<UiResult>> action, bool allowCancel = false)
    {
        if (busy) return;
        SetBusy(true, allowCancel);
        using var cts = new CancellationTokenSource();
        operationCts = cts;
        try
        {
            SaveUiSettings();
            var result = await action(cts.Token);
            SetStatus(result.Message, result.BrushKey);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetStatus("操作已取消", "WarnBrush");
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            SetStatus("请求超时，未收到结果。请检查网络和服务器状态后再试。", "WarnBrush");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, "DangerBrush");
        }
        finally
        {
            operationCts = null;
            SetBusy(false);
        }
    }

    private async void CheckServerButton_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync(async ct =>
        {
            SetStatus("正在检测云服网关与游戏频道服状态…", "MutedBrush");
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);
            var info = await client.GetInfoAsync(ct);
            return ServerResult(info);
        });
    }

    private UiResult ServerResult(Server110Info info)
    {
        UpdateServerDot(info);
        return info.AdapterReady
            ? new($"连接正常：{info.Profile}（直连 {info.ChannelHost}:{info.ChannelPort}）")
            : new($"网关已连接，但游戏服尚未就绪：{info.Notice}", "WarnBrush");
    }

    private void ApplyServerSettings(Launcher110Settings updated)
    {
        bool changed = settings.ServerUrl != updated.ServerUrl || settings.CertificateSha256 != updated.CertificateSha256;
        updated.SaveTo(settingsPath);
        settings = updated;
        if (changed) PasswordInput.Clear();
        RefreshServerDisplay();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveUiSettings();
        var dialog = new SettingsWindow(settings) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ApplyServerSettings(dialog.UpdatedSettings);
            _ = ProbeServerSilentlyAsync();
            SetStatus("服务器设置已保存", "SuccessBrush");
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择 110CN 客户端目录中的 DNF.exe",
            Filter = "DNF 客户端 (DNF.exe)|DNF.exe",
            CheckFileExists = true,
            FileName = "DNF.exe"
        };
        if (Directory.Exists(settings.ClientDirectory))
            picker.InitialDirectory = settings.ClientDirectory;
        if (picker.ShowDialog(this) != true)
            return;

        settings = settings with { ClientDirectory = Path.GetDirectoryName(picker.FileName)! };
        settings.SaveTo(settingsPath);
        var status = RefreshClientStatus();
        SetStatus(status.Summary, status.IsReady ? "SuccessBrush" : "WarnBrush");
    }

    private async void RemoveAceButton_Click(object sender, RoutedEventArgs e)
    {
        var status = RefreshClientStatus();
        if (!status.DirectoryExists)
        {
            SetStatus("请先选择 110CN 客户端目录", "WarnBrush");
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "将把检测到的 ACE 组件移出并无损备份至客户端 .dnf110-backup 目录，不会修改或替换 DNF.exe。\n\n随时可点击“还原 ACE 备份”恢复。是否继续？",
            "移出 ACE 组件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await RunAsync(async ct => await Task.Run(() =>
        {
            Dispatcher.Invoke(() => SetStatus("正在移出并备份 ACE 组件…", "MutedBrush"));
            return Client110Preparation.RemoveAce(settings.ClientDirectory);
        }, ct));
    }

    private async void RestoreAceButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "确定要从 .dnf110-backup 还原 ACE 组件吗？（不会改动 DNF.exe）",
            "还原 ACE 备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await RunAsync(async ct => await Task.Run(() =>
        {
            Dispatcher.Invoke(() => SetStatus("正在还原 ACE 组件备份…", "MutedBrush"));
            return Client110Preparation.RestoreAce(settings.ClientDirectory);
        }, ct));
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await RunClientUpdateAsync();
    }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateCredentials(out string account, out string password, forRegistration: true)) return;

        await RunAsync(async ct =>
        {
            SetStatus("正在向云服网关注册新账号…", "MutedBrush");
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);
            return await client.RegisterAsync(account, password, ct);
        });
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateCredentials(out string account, out string password, forRegistration: false)) return;

        if (string.IsNullOrWhiteSpace(settings.ClientDirectory) || !Directory.Exists(settings.ClientDirectory))
        {
            BrowseButton_Click(sender, e);
            if (string.IsNullOrWhiteSpace(settings.ClientDirectory) || !Directory.Exists(settings.ClientDirectory))
                return;
        }

        var status = RefreshClientStatus();
        if (!status.IsReady && !Cloud110Client.HasPendingUpdate(settings.ClientDirectory))
        {
            SetStatus(status.Summary, "WarnBrush");
            return;
        }

        int cleanedOnStart = TclsSharedMemoryLauncher.CleanupZombieClients(settings.ClientDirectory);
        if (cleanedOnStart > 0)
            SetStatus($"已自动清理 {cleanedOnStart} 个退出后残留的 DNF.exe 后台进程，继续启动…", "MutedBrush");

        if (TclsSharedMemoryLauncher.IsClientRunning(settings.ClientDirectory))
        {
            SetStatus("当前客户端已在运行中，请先关闭后再启动", "WarnBrush");
            return;
        }

        bool shouldClose = false;
        await RunAsync(async ct =>
        {
            using var client = new Cloud110Client(settings.ServerUrl, settings.CertificateSha256);

            if (AutoUpdateCheck.IsChecked == true)
            {
                var progress = CreateUpdateProgress();
                SetStatus("正在检查客户端资源更新…", "MutedBrush");
                if (await client.TryUpdateLauncherAsync(settings.ClientDirectory, progress, ct))
                {
                    Application.Current.Shutdown();
                    return "正在重启登录器";
                }
                await client.CheckAndApplyUpdatesAsync(settings.ClientDirectory, progress, ct);
            }

            // Recheck after downloads and keep the directory locked until the game takes over.
            using var lease = await Task.Run(() => Cloud110Client.RecoverAndLock(settings.ClientDirectory), ct);
            var ready = RefreshClientStatus();
            if (!ready.IsReady) return new UiResult(ready.Summary, "WarnBrush");
            ct.ThrowIfCancellationRequested();
            CancelButton.Visibility = Visibility.Collapsed;
            ProgressBar.IsIndeterminate = true;
            SetStatus("正在验证云服账号并签发原生直连票据…", "MutedBrush");

            var session = await client.LoginAsync(account, password, ct);
            if (RememberPasswordCheck.IsChecked == true)
            {
                try { credentials.SaveAuthenticated(settings.ServerUrl, account, password); }
                catch { /* 不阻断登录 */ }
            }

            Launch110Grant grant;
            try
            {
                grant = await client.RequestLaunchAsync(session.Token, ct);
            }
            finally
            {
                await client.LogoutBestEffortAsync(session.Token);
            }

            byte[] token16 = Convert.FromHexString(grant.NativeTokenHex);
            ct.ThrowIfCancellationRequested();
            SetStatus($"正在启动 DNF.exe 直连 {grant.ChannelHost}:{grant.ChannelPort}…", "MutedBrush");

            activeLaunchHandle?.Dispose();
            activeLaunchHandle = TclsSharedMemoryLauncher.Launch(
                settings.ClientDirectory,
                grant.ChannelHost,
                grant.ChannelPort,
                grant.Uin,
                token16);

            uint launchedPid = activeLaunchHandle.ProcessId;
            StartZombieExitWatcher(launchedPid);
            if (settings.ShowDps && grant.DpsTicket is { Length: 64 } ticket)
                DpsWindow.Start(launchedPid, settings, ticket);
            if (grant.JarTicket is { Length:64 } jarTicket)
            {
                var panel = JarWindow.Attach(launchedPid,settings,jarTicket,CloseAfterLaunchCheck.IsChecked == true);
                jarWindow = panel;
                if (panel is not null)
                    panel.Closed += (_,_) => { if (ReferenceEquals(jarWindow,panel)) jarWindow=null; };
            }
            var handleToRelease = activeLaunchHandle;
            _ = Task.Delay(TimeSpan.FromSeconds(12)).ContinueWith(_ => Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(activeLaunchHandle, handleToRelease))
                {
                    handleToRelease.Dispose();
                    activeLaunchHandle = null;
                }
            }));

            if (CloseAfterLaunchCheck.IsChecked == true)
            {
                SetStatus($"已启动 DNF.exe（PID {launchedPid}），等待初始化交接完成…", "SuccessBrush");
                await Task.Delay(TimeSpan.FromSeconds(8), ct);
                shouldClose = true;
            }

            return $"游戏已启动（PID {launchedPid}，直连 {grant.ChannelHost}:{grant.ChannelPort}，票据有效至 {grant.ExpiresUtc.ToLocalTime():HH:mm}），现可随时关闭登录器";
        }, allowCancel: true);

        if (shouldClose)
            Close();
    }

    private void StartZombieExitWatcher(uint processId)
    {
        exitWatchCts?.Cancel();
        exitWatchCts?.Dispose();
        var cts = new CancellationTokenSource();
        exitWatchCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            bool cleaned = await TclsSharedMemoryLauncher.WatchForZombieExitAsync(processId, token).ConfigureAwait(false);
            if (!cleaned || token.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!busy)
                    SetStatus("检测到游戏窗口已关闭但后台残留，已自动清理 DNF.exe 进程。", "MutedBrush");
            });
        }, CancellationToken.None);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        operationCts?.Cancel();
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !busy)
            StartButton_Click(sender, e);
    }

    private bool ValidateCredentials(out string account, out string password, bool forRegistration)
    {
        account = AccountInput.Text.Trim();
        password = PasswordInput.Password;
        if (string.IsNullOrWhiteSpace(account))
        {
            SetStatus("请输入账号", "WarnBrush");
            AccountInput.Focus();
            return false;
        }
        if (forRegistration && (account.Length < 3 || account.Length > 32 || !account.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
        {
            SetStatus("注册账号须为 3~32 位字母、数字或下划线", "WarnBrush");
            AccountInput.Focus();
            return false;
        }
        if (string.IsNullOrEmpty(password))
        {
            SetStatus("请输入密码", "WarnBrush");
            PasswordInput.Focus();
            return false;
        }
        if (forRegistration && password.Length < 8)
        {
            SetStatus("注册密码至少需要 8 位字符", "WarnBrush");
            PasswordInput.Focus();
            return false;
        }
        return true;
    }
}
