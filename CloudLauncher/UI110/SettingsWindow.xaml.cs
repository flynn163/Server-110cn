using System.Windows;

namespace DNF110.CloudLauncher;

public partial class SettingsWindow : Window
{
    public Launcher110Settings UpdatedSettings { get; private set; }

    public SettingsWindow(Launcher110Settings current)
    {
        InitializeComponent();
        DefaultAddress.Text = $"默认：{Launcher110Settings.DefaultServerUrl}";
        UpdatedSettings = current;
        ServerUrlInput.Text = current.ServerUrl;
        FingerprintInput.Text = current.CertificateSha256;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string url = Launcher110Settings.NormalizeServerUrl(ServerUrlInput.Text);
            if (string.IsNullOrEmpty(url))
                throw new ArgumentException("请填写云服 HTTPS 网关地址。");

            string pin = Launcher110Settings.NormalizeFingerprint(FingerprintInput.Text);
            if (pin.Length is not (0 or 64))
                throw new ArgumentException("证书 SHA-256 指纹须为 64 位十六进制字符（或留空）。");

            UpdatedSettings = UpdatedSettings with
            {
                ServerUrl = url,
                CertificateSha256 = pin
            };
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }
}
