using System.Net.Http.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal sealed record GmIdentity(Guid DatabaseId, string[] Accounts, bool All, bool DisableExpirations);

internal sealed class GmBackend(string root, Guid id, LocalGmPolicy policy,
    MySqlCharacterDirectory? directory, HttpClient? remote) : IDisposable
{
    public Guid DatabaseId { get; } = id;
    public LocalGmPolicy Policy { get; } = policy;

    internal static GmBackend Local(string root, EffectiveConfiguration config, LocalGmPolicy policy)
    {
        var db = MySqlRuntimeConfiguration.Load(config.Settings);
        return new(root, db.DatabaseId, policy, new MySqlCharacterDirectory(db.Factory, db.DatabaseId), null);
    }

    internal static async Task<GmBackend> ConnectAsync(string port, string hash)
    {
        if (!ushort.TryParse(port, out var number) || number == 0 || hash.Length != 64)
            throw new InvalidOperationException("GM tunnel port or local PVF missing.");
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{number}/gm/"), Timeout = TimeSpan.FromSeconds(130)
        };
        try
        {
            client.DefaultRequestHeaders.Add("X-GM-Key", Convert.ToHexString(GmGatewayBridge.ReadKey()));
            client.DefaultRequestHeaders.Add("X-GM-Pvf", hash);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var identity = await SendAsync<GmIdentity>(client, "identity", new {}, deadline.Token);
            client.DefaultRequestHeaders.Add("X-GM-Database", identity.DatabaseId.ToString("D"));
            LocalFixedExpirationPolicy.DisableFixedExpirations = identity.DisableExpirations;
            return new("", identity.DatabaseId, new(identity.Accounts, identity.All), null, client);
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<T> SendAsync<T>(HttpClient client, string op, object value, CancellationToken token)
    {
        try
        {
            using var response = await client.PostAsJsonAsync(op, value, token);
            if (!response.IsSuccessStatusCode)
                throw new IOException($"GM gateway {op}: HTTP {(int)response.StatusCode}. Check tunnel, key, database and PVF. Verify original request before retry.");
            return await response.Content.ReadFromJsonAsync<T>(token) ?? throw new IOException("Missing GM reply.");
        }
        catch (HttpRequestException e) { throw new IOException("GM tunnel unavailable. Verify original request before retry.", e); }
    }

    public async Task<bool> RunningAsync(string hash, CancellationToken token)
    {
        if (remote is null) return GmWebCommand.ServerRunning(root, DatabaseId, hash);
        try { return await SendAsync<bool>(remote, "ready", new {}, token); }
        catch (IOException) { return false; }
    }

    public Task<CharacterDirectorySnapshot> ReadAsync(CancellationToken token, ushort? characterId = null) =>
        remote is null ? directory!.ReadAsync(token, characterId)
                       : SendAsync<CharacterDirectorySnapshot>(remote, "characters", new { characterId }, token);

    public Task<LocalGmAdminReply> CallAdminAsync(LocalGmAdminRequest request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallAdminAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmAdminReply>(remote, "Admin", request, token);

    public Task<LocalGmOperatorReply> CallMailAsync(LocalGmMailGrantCommand request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallMailAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmOperatorReply>(remote, "Mail", request, token);

    public Task<LocalGmMailBatchReply> CallMailBatchAsync(LocalGmMailBatchCommand request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallMailBatchAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmMailBatchReply>(remote, "MailBatch", request, token);

    public Task<LocalGmOperatorReply> CallWalletAsync(LocalGmWalletGrantCommand request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallWalletAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmOperatorReply>(remote, "Wallet", request, token);

    public Task<LocalGmWalletBatchReply> CallWalletBatchAsync(LocalGmWalletBatchCommand request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallWalletBatchAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmWalletBatchReply>(remote, "WalletBatch", request, token);

    public Task<LocalGmOperatorReply> CallQuestChapterAsync(LocalGmQuestChapterCommand request, CancellationToken token) =>
        remote is null ? LocalGmOperatorService.CallQuestChapterAsync(root, request, token, DatabaseId)
                       : SendAsync<LocalGmOperatorReply>(remote, "QuestChapter", request, token);

    public void Dispose() => remote?.Dispose();
}
