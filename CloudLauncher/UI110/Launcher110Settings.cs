using System.IO;
using System.Text.Json;

namespace DNF110.CloudLauncher;

public sealed record Launcher110Settings(
    string ServerUrl = Launcher110Settings.DefaultServerUrl,
    string CertificateSha256 = Launcher110Settings.DefaultCertificateSha256,
    string ClientDirectory = "",
    string Account = "",
    bool RememberAccount = true,
    bool RememberPassword = false,
    bool AutoCheckUpdates = true,
    bool CloseAfterLaunch = false,
    bool ShowDps = true)
{
    public const string DefaultServerUrl = Launcher110Profile.ServerUrl;
    public const string DefaultCertificateSha256 = Launcher110Profile.CertificateSha256;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static string ProfileDirectory(string root)
    {
        string name = Launcher110Profile.DirectoryName;
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
            name.TrimEnd(' ', '.') != name || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid launcher profile directory.");
#if LAUNCHER110_ISOLATED_PROFILE
        if (name.Equals("DNF110CloudLauncher", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An isolated launcher cannot use the shared settings directory.");
#endif
        return Path.Combine(root, name);
    }

    public static string SettingsDirectory => ProfileDirectory(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");
    public static string CredentialPath => Path.Combine(SettingsDirectory, "remembered-credential.bin");

    public static string FindDefaultClientDirectory(string? baseDirectory = null)
    {
        string root = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(root, "DNF.exe")) && File.Exists(Path.Combine(root, "Script.pvf")))
            return root;
        return "";
    }

    public static Launcher110Settings Load() => LoadFrom(SettingsPath);

    internal static Launcher110Settings LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<Launcher110Settings>(File.ReadAllText(path), Json);
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.ClientDirectory) || !Directory.Exists(loaded.ClientDirectory))
                    {
                        string autoDir = FindDefaultClientDirectory();
                        if (!string.IsNullOrEmpty(autoDir))
                            loaded = loaded with { ClientDirectory = autoDir };
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // 配置损坏时回退默认值
        }
        return new Launcher110Settings(ClientDirectory: FindDefaultClientDirectory());
    }

    public void Save() => SaveTo(SettingsPath);

    internal void SaveTo(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    public static string NormalizeFingerprint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return new string(raw.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
    }

    public static string NormalizeServerUrl(string? raw)
    {
        string value = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(value)) return "";
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException($"服务器地址必须是有效的 HTTPS 地址，例如 {DefaultServerUrl}");
        return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
    }
}
