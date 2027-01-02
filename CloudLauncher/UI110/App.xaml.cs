using System.IO;
using System.Text;
using System.Windows;
using DNF100.Updates;
using DNF100.CloudLauncher;

namespace DNF110.CloudLauncher;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 1 && e.Args[0] == "--self-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = RunSelfTest(e.Args.Length >= 2 ? e.Args[1] : null);
            Shutdown(code);
            return;
        }

        base.OnStartup(e);
        try
        {
            if (await LauncherUpdateHandoff.TryRunHelperAsync(e.Args))
            {
                Shutdown(Environment.ExitCode);
                return;
            }
            var window = new MainWindow();
            if (LauncherUpdateHandoff.TryReadCompletion(e.Args, out string message))
                window.Title = "DNF110 · " + message;
            MainWindow = window;
            window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "登录器启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static int RunSelfTest(string? dumpFixturePath)
    {
        try
        {
            JarWindow.VerifyPanel();
            DpsWindow.VerifyPanel();
            // 1. 共享内存二进制布局自检（与 local_startup_fixture.py 对齐）
            byte[] payload = TclsSharedMemoryLauncher.BuildSharedMemoryPayload(
                pid: 12345u,
                executablePath: @"C:\Test\DNF.exe",
                channelHost: new Uri(Launcher110Settings.DefaultServerUrl).Host,
                channelPort: 28001,
                uin: 1u,
                token16: Encoding.ASCII.GetBytes("LOCAL-ONLY-TEST!"));
            if (payload.Length != TclsSharedMemoryLauncher.MappingSize)
                throw new InvalidOperationException("Shared memory length mismatch.");
            if (!string.IsNullOrWhiteSpace(dumpFixturePath))
                File.WriteAllBytes(dumpFixturePath, payload);

            // 2. 默认服务器地址与指纹归一化校验
            var endpoint = new Uri(Launcher110Settings.DefaultServerUrl);
            if (Launcher110Settings.NormalizeServerUrl(endpoint.Authority + "/") != Launcher110Settings.DefaultServerUrl)
                throw new InvalidOperationException("ServerUrl normalization failed.");
            var fingerprint = Launcher110Settings.DefaultCertificateSha256;
            if (fingerprint.Length != 64 ||
                Launcher110Settings.NormalizeFingerprint(BitConverter.ToString(Convert.FromHexString(fingerprint))) != fingerprint)
                throw new InvalidOperationException("Default fingerprint invalid.");

            // The previous 110 executable allowlist and the regular 100 profile remain supported.
            UpdateRules.ValidatePath("DNF.exe", UpdateRules.Profile110);
            UpdateRules.ValidatePath("Script.pvf", UpdateRules.Profile);
            try
            {
                UpdateRules.ValidatePath("DNF.exe", UpdateRules.Profile);
                throw new InvalidOperationException("The 100 profile unexpectedly accepted DNF.exe.");
            }
            catch (InvalidDataException)
            {
            }

            // Legacy parent-process flags must never reactivate client ending hooks.
            string[] legacyFlags = ["QT110_BAKAL_CLOUD", "QT110_BAKAL_FLIP_TEST"];
            string?[] previousFlags = legacyFlags.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                foreach (string flag in legacyFlags) Environment.SetEnvironmentVariable(flag, "1");
                string block = TclsSharedMemoryLauncher.BuildEnvironmentBlock();
                string[] entries = block.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (entries.Any(entry => legacyFlags.Any(flag => entry.StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("Legacy Bakal hooks must not be enabled in the child environment.");
                if (!entries.Contains("__COMPAT_LAYER=RunAsInvoker") || !block.EndsWith("\0\0", StringComparison.Ordinal))
                    throw new InvalidOperationException("Native launch environment framing failed.");
            }
            finally
            {
                for (int i = 0; i < legacyFlags.Length; i++) Environment.SetEnvironmentVariable(legacyFlags[i], previousFlags[i]);
            }

            // 2.5 僵尸 DNF.exe 判定边界自检（绝不误杀正常游玩或刚启动 15 秒内的进程）
            if (TclsSharedMemoryLauncher.IsZombieCandidate(hasVisibleWindow: true, TimeSpan.FromMinutes(10), TclsSharedMemoryLauncher.ZombieProcessGracePeriod))
                throw new InvalidOperationException("Visible DNF window must never be classified as a zombie.");
            if (TclsSharedMemoryLauncher.IsZombieCandidate(hasVisibleWindow: false, TimeSpan.FromSeconds(14), TclsSharedMemoryLauncher.ZombieProcessGracePeriod))
                throw new InvalidOperationException("Newly started DNF process inside grace period must not be classified as a zombie.");
            if (!TclsSharedMemoryLauncher.IsZombieCandidate(hasVisibleWindow: false, TimeSpan.FromSeconds(15), TclsSharedMemoryLauncher.ZombieProcessGracePeriod))
                throw new InvalidOperationException("Hidden DNF process past grace period must be classified as a zombie.");
            _ = TclsSharedMemoryLauncher.HasVisibleTopLevelWindow(Environment.ProcessId);

            // 3. 客户端检测与 ACE 移出/还原隔离自检（验证绝不修改或替换 DNF.exe）
            string tempDir = Path.Combine(Path.GetTempPath(), "dnf110-launcher-selftest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                VerifySettingsIsolation(tempDir);
                DNF110.CloudLauncher.MainWindow.VerifyLoginSettings(tempDir);
                Directory.CreateDirectory(Path.Combine(tempDir, "AntiCheatExpert"));
                Directory.CreateDirectory(Path.Combine(tempDir, "TCLS"));
                File.WriteAllText(Path.Combine(tempDir, "AntiCheatExpert", "dummy.dat"), "ace");
                File.WriteAllText(Path.Combine(tempDir, "ACE-Helper.exe"), "ace");
                File.WriteAllText(Path.Combine(tempDir, "TCLS", "ACE-Helper.exe"), "ace");
                File.WriteAllText(Path.Combine(tempDir, "Script.pvf"), "pvf");
                string dnfPath = Path.Combine(tempDir, "DNF.exe");
                File.WriteAllText(dnfPath, "custom-distributed-dnf-exe");

                var statusBefore = Client110Preparation.Inspect(tempDir);
                if (statusBefore.IsReady || !statusBefore.HasDnfExe || !statusBefore.HasScriptPvf || statusBefore.PresentAceComponents.Length != 3)
                    throw new InvalidOperationException("Initial inspect did not detect ACE components.");

                Client110Preparation.RemoveAce(tempDir);
                var statusAfter = Client110Preparation.Inspect(tempDir);
                if (!statusAfter.IsReady || !statusAfter.HasAceBackup || statusAfter.PresentAceComponents.Length != 0)
                    throw new InvalidOperationException("Client should be ready immediately after removing ACE.");
                if (File.ReadAllText(dnfPath) != "custom-distributed-dnf-exe")
                    throw new InvalidOperationException("DNF.exe must never be modified or replaced.");

                VerifyLocalRecovery(tempDir);
                VerifyIncompleteBackup(tempDir);
                Client110Preparation.RestoreAce(tempDir);
                var statusRestored = Client110Preparation.Inspect(tempDir);
                if (statusRestored.PresentAceComponents.Length != 3 || statusRestored.HasAceBackup)
                    throw new InvalidOperationException("ACE restore failed.");
                if (File.ReadAllText(dnfPath) != "custom-distributed-dnf-exe")
                    throw new InvalidOperationException("DNF.exe must remain untouched after ACE restore.");
                if (!File.Exists(Path.Combine(tempDir, Client110Preparation.BackupFolderName, "old-backup.dat")))
                    throw new InvalidOperationException("Unrelated backups must survive restore.");

                if (Launcher110Settings.FindDefaultClientDirectory(tempDir) != tempDir)
                    throw new InvalidOperationException("Default client directory auto-detection failed.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }

            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "dnf110-launcher-selftest-error.txt"), ex.ToString());
            return 1;
        }
    }

    private static void VerifyIncompleteBackup(string root)
    {
        string saved = Path.Combine(root, Client110Preparation.BackupFolderName);
        string missing = Path.Combine(saved, "ace", "TCLS", "ACE-Helper.exe");
        string duplicate = Path.Combine(root, "ACE-Helper.exe");
        File.WriteAllText(Path.Combine(saved, "old-backup.dat"), "unrelated");
        void Refuse()
        {
            try
            {
                Client110Preparation.RestoreAce(root);
                throw new InvalidOperationException("A partial restore reported success.");
            }
            catch (IOException) { }
            if (!File.Exists(Path.Combine(saved, "backup-manifest.json"))
                || !File.Exists(Path.Combine(saved, "ace", "AntiCheatExpert", "dummy.dat")))
                throw new InvalidOperationException("Failed restore lost the manifest or moved an earlier component.");
        }

        File.Move(missing, missing + ".hold");
        Refuse();
        File.Move(missing + ".hold", missing);
        File.WriteAllText(duplicate, "new");
        Refuse();
        if (File.ReadAllText(duplicate) != "new") throw new InvalidOperationException("A newer component was overwritten.");
        File.Delete(duplicate);
        using (File.Open(missing, FileMode.Open, FileAccess.Read, FileShare.None)) Refuse();
    }

    private static void VerifyLocalRecovery(string root)
    {
        string id = Guid.NewGuid().ToString("N");
        string state = Path.Combine(root, Cloud110Client.UpdateFolderName);
        string backup = Directory.CreateDirectory(Path.Combine(state, id, "backup")).FullName;
        string pvf = Path.Combine(root, "Script.pvf");
        File.Move(pvf, Path.Combine(backup, "0"));
        var file = new { path = "Script.pvf", size = 5, sha256 = new string('A', 64) };
        var journal = new
        {
            schema = 1, transaction = id, committed = false,
            manifest = new { schema = 1, profile = UpdateRules.Profile110, version = "test", files = new[] { file } },
            changes = new[] { new { file, hadOriginal = true } }
        };
        File.WriteAllText(Path.Combine(state, "pending.json"), System.Text.Json.JsonSerializer.Serialize(journal));
        if (!Cloud110Client.HasPendingUpdate(root) || Client110Preparation.Inspect(root).IsReady)
            throw new InvalidOperationException("Interrupted update fixture was not detected.");
        using var lease = Cloud110Client.RecoverAndLock(root);
        if (Cloud110Client.HasPendingUpdate(root) || File.ReadAllText(pvf) != "pvf" || !Client110Preparation.Inspect(root).IsReady)
            throw new InvalidOperationException("Offline launch did not restore the previous client.");
        try
        {
            using var second = Cloud110Client.RecoverAndLock(root);
            throw new InvalidOperationException("Another launcher acquired an active game directory.");
        }
        catch (IOException) { }
    }

    private static void VerifySettingsIsolation(string root)
    {
        string dir = Launcher110Settings.ProfileDirectory(root);
        string path = Path.Combine(dir, "settings.json");
        string other = Path.Combine(root, "DNF110CloudLauncher");
        if (dir.Equals(other, StringComparison.OrdinalIgnoreCase))
            other = Path.Combine(root, "DNF110CloudLauncher-Other");
        Directory.CreateDirectory(other);
        string foreign = Path.Combine(other, "settings.json");
        const string oldSettings = """{"serverUrl":"https://other.invalid:7443","showDps":false}""";
        File.WriteAllText(foreign, oldSettings);
        var fresh = Launcher110Settings.LoadFrom(path);
        if (fresh.ServerUrl != Launcher110Settings.DefaultServerUrl ||
            fresh.CertificateSha256 != Launcher110Settings.DefaultCertificateSha256 ||
            Path.GetDirectoryName(Launcher110Settings.CredentialPath) != Launcher110Settings.SettingsDirectory)
            throw new InvalidOperationException("Launcher settings crossed profiles.");
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, """{"serverUrl":"https://saved.invalid:7443","showDps":false}""");
        var saved = Launcher110Settings.LoadFrom(path);
        if (saved.ServerUrl != "https://saved.invalid:7443" || saved.ShowDps || File.ReadAllText(foreign) != oldSettings)
            throw new InvalidOperationException("Launcher did not preserve its own saved profile.");
    }
}
