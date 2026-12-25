using System.IO;
using System.Windows;
using DNF100.CloudLauncher;

namespace DNF110.CloudLauncher;

public partial class MainWindow
{
    // The window stays hidden. Settings and saved logins are confined to the synthetic test directory.
    internal static void VerifyLoginSettings(string root)
    {
        const string origin = "https://first.invalid:7443";
        string config = Path.Combine(root, "guest.json");
        string saved = Path.Combine(root, "login.bin");
        var store = new RememberedCredentialStore(saved);
        store.SaveAuthenticated(origin, "alpha", "synthetic-only");
        string original = System.Text.Json.JsonSerializer.Serialize(new
        {
            serverUrl = origin, clientDirectory = root, rememberAccount = false, autoCheckUpdates = false
        });
        File.WriteAllText(config, original);
        var panel = new MainWindow(config, saved);
        try
        {
            panel.SaveUiSettings();
            if (File.ReadAllText(config) != original || !File.Exists(saved))
                throw new InvalidOperationException("An unchanged guest session modified saved settings.");
            panel.RememberPasswordCheck.IsChecked = true;
            panel.RememberPassword_Click(panel, new RoutedEventArgs());
            panel.AccountInput.Text = "alpha";
            if (panel.PasswordInput.Password != "synthetic-only")
                throw new InvalidOperationException("A matching saved login was not restored.");
            panel.AccountInput.Text = "beta";
            if (panel.PasswordInput.Password.Length != 0)
                throw new InvalidOperationException("An account change kept another password.");
            panel.AccountInput.Text = "alpha";
            panel.ApplyServerSettings(panel.settings with { ServerUrl = "https://second.invalid:7443" });
            if (panel.PasswordInput.Password.Length != 0)
                throw new InvalidOperationException("A server change kept another password.");
            panel.RememberPasswordCheck.IsChecked = false;
            panel.RememberPassword_Click(panel, new RoutedEventArgs());
            if (File.Exists(saved)) throw new InvalidOperationException("User did not forget the saved login.");

            panel.RunAsync(_ => Task.FromException<UiResult>(new TaskCanceledException())).GetAwaiter().GetResult();
            if (!panel.StatusText.Text.Contains("超时")) throw new InvalidOperationException("Timeout reported as cancellation.");
            panel.RunAsync(ct =>
            {
                panel.CancelButton_Click(panel, new RoutedEventArgs());
                return Task.FromCanceled<UiResult>(ct);
            }).GetAwaiter().GetResult();
            if (!panel.StatusText.Text.Contains("已取消")) throw new InvalidOperationException("User cancellation reported as timeout.");
            panel.RunAsync(_ => Task.FromResult(panel.ServerResult(new("", "", "", false, "", "", null, null))))
                .GetAwaiter().GetResult();
            if (panel.StatusText.Foreground != panel.FindResource("WarnBrush") || panel.StatusText.Foreground != panel.ServerDot.Fill)
                throw new InvalidOperationException("Unavailable game channel was marked ready.");
        }
        finally { panel.Close(); }
    }
}
