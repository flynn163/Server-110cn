using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DNF100.CloudLauncher;
using DNF100.Updates;
using DNF110.Danjin;
using System.IO;

namespace DNF110.CloudLauncher;

public sealed record Server110Info(
    string Service,
    string Version,
    string Profile,
    bool AdapterReady,
    string Notice,
    string Transport,
    string? ChannelHost,
    int? ChannelPort);

public sealed record Login110Session(string Token, DateTimeOffset ExpiresUtc, string AccountMid);

public sealed record Launch110Grant(
    string Profile,
    string AccountMid,
    uint Uin,
    string NativeTokenHex,
    string Transport,
    string ChannelHost,
    int ChannelPort,
    DateTimeOffset ExpiresUtc)
{
    public string? JarTicket { get; init; }
    public string? DpsTicket { get; init; }
}

internal sealed record DpsMember(ushort Id, string Name, byte Job);
internal sealed record DpsView(long ElapsedMs, bool Cleared, DpsRow[] Rows,
    DpsMember[]? Members = null, ushort[]? Alive = null, Guid RunId = default)
{
    public bool Live { get; init; }
}
internal sealed record DpsRow(string Name, decimal Damage, decimal Percent, decimal Dps, byte? Job = null);

internal sealed record GatewayError(string Code, string Message);

/// <summary>
/// 110CN 云服网关客户端（HTTPS + 证书 SHA-256 指纹锁定 + 账号注册/登录/直连票据签发 + 资源自动更新）。
/// </summary>
public sealed class Cloud110Client : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;
    private readonly string certificatePin;

    public Cloud110Client(string serverUrl, string certificateSha256)
    {
        string normalizedUrl = Launcher110Settings.NormalizeServerUrl(serverUrl);
        certificatePin = Launcher110Settings.NormalizeFingerprint(certificateSha256);
        if (certificatePin.Length is not (0 or 64))
            throw new ArgumentException("证书 SHA-256 指纹须为空（使用系统受信证书）或 64 位十六进制字符。");

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) => IsCertificateTrusted(cert, errors, certificatePin)
        };
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(normalizedUrl + "/"),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public static bool IsCertificateTrusted(X509Certificate2? certificate, SslPolicyErrors errors, string expectedPin)
    {
        if (certificate is null) return false;
        if (!string.IsNullOrEmpty(expectedPin))
        {
            string actual = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
            return CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actual),
                Convert.FromHexString(expectedPin));
        }
        return errors == SslPolicyErrors.None;
    }

    internal async Task<JarReply> DanjinAsync(string ticket, JarAction action, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/danjin");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",ticket);
        request.Content = JsonContent.Create(action,options:Json);
        using var response = await http.SendAsync(request,token);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<JarReply>(Json,token) ?? throw new InvalidDataException();
        if (reply.State is "Opened" or "Salvaged" or "Rejected" && reply.Operation != action.Operation)
            throw new InvalidDataException("回执与本次操作不匹配");
        return reply;
    }

    private bool OfficialGateway => http.BaseAddress?.GetLeftPart(UriPartial.Authority) == Launcher110Settings.DefaultServerUrl
        && certificatePin == Launcher110Settings.DefaultCertificateSha256;

    // 只接受内置发行渠道的清单。改填服务器地址不能授权任何新的游戏程序。
    internal async Task<UpdateFile?> ReadDpsImageAsync(CancellationToken token)
    {
        if (!OfficialGateway) return null;
        using var response = await http.GetAsync("api/v1/updates/manifest.json",
            HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(UpdateRules.MaximumManifestBytes, token).ConfigureAwait(false);
        var manifest = await response.Content.ReadFromJsonAsync<UpdateManifest>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("客户端更新清单为空。");
        UpdateRules.Validate(manifest, UpdateRules.Profile110);
        return manifest.Files.SingleOrDefault(f => f.Path.Equals("DNF.exe", StringComparison.OrdinalIgnoreCase));
    }

    internal async Task<bool> TryUpdateLauncherAsync(string directory, IProgress<UpdateProgress> progress, CancellationToken ct)
    {
        // Editing the server field never grants a third party permission to replace the launcher.
        if (!OfficialGateway) return false;
        bool GameOpen() => Directory.Exists(directory) && TclsSharedMemoryLauncher.IsClientRunning(directory);
        if (GameOpen()) return false;
        var executable = Environment.ProcessPath ?? throw new IOException("无法确认当前登录器。");
        var updater = new LauncherSelfUpdater(http, executable, typeof(App).Assembly.GetName().Version!, UpdateRules.Profile110);
        var candidate = await updater.PrepareAsync(progress,ct);
        if (candidate is null) return false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (GameOpen()) throw new IOException("游戏已启动，请退出游戏后再更新登录器。");
            progress.Report(new($"登录器 {candidate.Version} 已校验，正在重启…",100,false));
            await LauncherUpdateHandoff.BeginAsync(candidate.Path,candidate.Sha256,ct);
            return true;
        }
        catch
        {
            try { LauncherSelfUpdater.Discard(candidate); }
            catch (Exception e) when(e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    internal async Task<DpsView?> ReadDpsAsync(string ticket, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/dps");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DpsView>(Json, token).ConfigureAwait(false);
    }

    public async Task<Server110Info> GetInfoAsync(CancellationToken token = default)
    {
        using var response = await http.GetAsync("api/v1/info", token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var info = await response.Content.ReadFromJsonAsync<Server110Info>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("网关返回空的服务信息。");
        if (info.Profile != UpdateRules.Profile110 || info.Transport != "native-c1-direct-v1")
            throw new InvalidOperationException($"服务器档案不匹配（期望 {UpdateRules.Profile110}/native-c1-direct-v1，实际 {info.Profile}/{info.Transport}）。");
        return info;
    }

    public async Task<string> RegisterAsync(string account, string password, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/register", new { account, password }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false), cancellationToken: token).ConfigureAwait(false);
        string registered = doc.RootElement.TryGetProperty("account", out var acc) ? acc.GetString() ?? account : account;
        return $"注册成功：{registered}，现在可以点击“开始游戏”";
    }

    public async Task<Login110Session> LoginAsync(string account, string password, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/login", new { account, password }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<Login110Session>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("登录返回数据为空。");
    }

    public async Task<Launch110Grant> RequestLaunchAsync(string sessionToken, CancellationToken token = default)
    {
        using var response = await http.PostAsJsonAsync("api/v1/launch", new { token = sessionToken }, Json, token).ConfigureAwait(false);
        await EnsureSuccessAsync(response, token).ConfigureAwait(false);
        var grant = await response.Content.ReadFromJsonAsync<Launch110Grant>(Json, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("未获取到游戏启动票据。");
        if (grant.Profile != UpdateRules.Profile110 || grant.Transport != "native-c1-direct-v1")
            throw new InvalidOperationException("服务端未启用 110CN 原生直连模式。");
        if (grant.Uin == 0 || string.IsNullOrWhiteSpace(grant.ChannelHost) || grant.ChannelPort is < 1 or > 65535
            || grant.NativeTokenHex?.Length != 32)
            throw new InvalidOperationException("服务端签发的 110CN 直连票据无效。");
        return grant;
    }

    public async Task LogoutBestEffortAsync(string sessionToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionToken);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await http.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 最佳努力吊销会话，不影响启动
        }
    }

    internal const string UpdateFolderName = ".dnf110-updates";

    internal static bool HasPendingUpdate(string directory) =>
        Directory.Exists(directory) && File.Exists(Path.Combine(directory, UpdateFolderName, "pending.json"));

    // Recovery is local even when automatic downloads are disabled or the gateway is unreachable.
    internal static IDisposable RecoverAndLock(string directory)
    {
        string root = Path.GetFullPath(directory);
        var transaction = new UpdateTransaction(root, Path.Combine(root, UpdateFolderName), UpdateRules.Profile110);
        var lease = transaction.Acquire();
        try
        {
            if (TclsSharedMemoryLauncher.IsClientRunning(root))
                throw new InvalidOperationException("当前客户端已在运行中，请先关闭游戏。");
            transaction.Recover();
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public async Task<string> CheckAndApplyUpdatesAsync(string clientDirectory, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        var updater = new ClientUpdater(
            http,
            clientDirectory,
            ensureIdle: () =>
            {
                if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
                    throw new InvalidOperationException("游戏正在运行中，请先关闭 DNF.exe 再检查或安装更新。");
            },
            expectedProfile: UpdateRules.Profile110,
            stateFolderName: UpdateFolderName);

        using var lease = updater.Acquire();
        try
        {
            return await updater.UpdateAsync(progress, token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            int code = (int)ex.StatusCode.Value;
            throw new InvalidOperationException(code == 503
                ? "更新服务暂时不可用（HTTP 503），请稍后重试或取消勾选“启动前自动检查更新”后再登录。"
                : $"检查客户端更新失败（HTTP {code}），请稍后重试或联系服主。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException("无法连接云服更新接口，请检查网络与服务器地址。", ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try
        {
            var err = await response.Content.ReadFromJsonAsync<GatewayError>(Json, token).ConfigureAwait(false);
            message = err?.Message;
        }
        catch { }
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
            ? $"服务器返回错误（HTTP {(int)response.StatusCode}）"
            : message);
    }

    public void Dispose() => http.Dispose();
}
