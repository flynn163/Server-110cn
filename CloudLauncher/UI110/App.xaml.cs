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

            // 3. 客户端检测与 ACE 移出/还原隔离自检（验证绝不修改或替换 DNF.exe）
            string tempDir = Path.Combine(Path.GetTempPath(), "dnf110-launcher-selftest-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                VerifySettingsIsolation(tempDir);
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

                Client110Preparation.RestoreAce(tempDir);
                var statusRestored = Client110Preparation.Inspect(tempDir);
                if (statusRestored.PresentAceComponents.Length != 3 || statusRestored.HasAceBackup)
                    throw new InvalidOperationException("ACE restore failed.");
                if (File.ReadAllText(dnfPath) != "custom-distributed-dnf-exe")
                    throw new InvalidOperationException("DNF.exe must remain untouched after ACE restore.");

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
