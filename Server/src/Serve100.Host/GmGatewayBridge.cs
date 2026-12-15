using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Serve100.Game;

namespace Serve100.Host;

// Only mounted on the gateway's dedicated loopback listener. Never load a PVF here.
public sealed class GmGatewayBridge
{
    public const int Port = 17872;
    private readonly string root;
    private readonly byte[] key;
    private readonly GmBackend backend;
    private readonly GmIdentity identity;
    private readonly SemaphoreSlim gate = new(1, 1);

    public static GmGatewayBridge? FromEnvironment() =>
        Environment.GetEnvironmentVariable("DNF_GM_ROOT") is { Length: > 0 } path
            ? new GmGatewayBridge(Path.GetFullPath(path)) : null;

    internal static byte[] ReadKey()
    {
        var path = Environment.GetEnvironmentVariable("DNF_GM_KEY_FILE") ?? throw new InvalidOperationException("GM key file required.");
        byte[] bytes = Convert.FromHexString(File.ReadAllText(path).Trim());
        if (bytes.Length != 32 || bytes.All(x => x == 0)) throw new InvalidOperationException("Expected a 32-byte random GM key.");
        return bytes;
    }

    private GmGatewayBridge(string root)
    {
        this.root = root;
        key = ReadKey();
        using var config = EffectiveConfiguration.Load(root);
        string[] accounts = config.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? [];
        bool all = config.Settings.GetValue<bool>("Gameplay:OperatorGmEnabled");
        backend = GmBackend.Local(root, config, new LocalGmPolicy(accounts, all));
        identity = new(backend.DatabaseId, accounts, all, config.Settings.GetValue<bool>("Gameplay:DisableFixedExpirations"));
    }

    public async Task HandleAsync(HttpContext context)
    {
        var req = context.Request;
        var res = context.Response;
        res.Headers.CacheControl = "no-store";
        if (context.Connection.LocalPort != Port || context.Connection.RemoteIpAddress is not { } ip ||
            !IPAddress.IsLoopback(ip) || !HttpMethods.IsPost(req.Method) || !req.HasJsonContentType() ||
            req.Headers.ContainsKey("Origin") || !Authorized(req.Headers["X-GM-Key"].ToString()))
        { res.StatusCode = 403; return; }

        if (req.ContentLength is > 524288) { res.StatusCode = 413; return; }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = 524288;
        string hash = req.Headers["X-GM-Pvf"].ToString();
        string? route = req.Path.Value;
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit) ||
            (route != "/gm/identity" && req.Headers["X-GM-Database"].ToString() != backend.DatabaseId.ToString("D")))
        { res.StatusCode = 409; return; }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(125));
        var token = deadline.Token;
        async Task<T> Read<T>() => await req.ReadFromJsonAsync<T>(token) ?? throw new InvalidDataException();
        async Task<T> AuthorizedRequest<T>()
        {
            T request = await Read<T>();
            bool Allowed(string? account) => account is not null && backend.Policy.CanOperate(account);
            bool permitted = request switch
            {
                LocalGmAdminRequest admin => admin.Op switch
                {
                    "online" or "notice" or "kick" => true,
                    "inspect" => Allowed(admin.Account),
                    "maintenance" => Allowed(admin.Maintenance?.Account),
                    _ => false
                },
                LocalGmMailGrantCommand mail => Allowed(mail.Account),
                LocalGmWalletGrantCommand wallet => Allowed(wallet.Account),
                LocalGmQuestChapterCommand quest => Allowed(quest.Account),
                LocalGmMailBatchCommand batch => batch.Items is { Length: > 0 and <= 100 }
                    && batch.Items.All(i => Allowed(i?.Account)),
                LocalGmWalletBatchCommand batch => batch.WalletItems is { Length: > 0 and <= 100 }
                    && batch.WalletItems.All(i => Allowed(i?.Account)),
                _ => false
            };
            return permitted ? request : throw new UnauthorizedAccessException();
        }
        try
        {
            if (!GmWebCommand.ServerRunning(root, backend.DatabaseId, hash))
            { res.StatusCode = 409; return; }
            if (!backend.Policy.OperatorAllAccounts && !backend.Policy.CanUse("local"))
            { res.StatusCode = 403; return; }
            if (route == "/gm/identity") { await res.WriteAsJsonAsync(identity, token); return; }
            if (route == "/gm/ready") { await res.WriteAsJsonAsync(true, token); return; }
            if (route == "/gm/characters")
            {
                var query = await Read<CharacterQuery>();
                await res.WriteAsJsonAsync(await backend.ReadAsync(token, query.CharacterId), token);
                return;
            }
            if (!await gate.WaitAsync(0, token)) { res.StatusCode = 429; return; }
            try
            {
                object reply = route switch
                {
                    "/gm/Admin" => await backend.CallAdminAsync(await AuthorizedRequest<LocalGmAdminRequest>(), token),
                    "/gm/Mail" => await backend.CallMailAsync(await AuthorizedRequest<LocalGmMailGrantCommand>(), token),
                    "/gm/MailBatch" => await backend.CallMailBatchAsync(await AuthorizedRequest<LocalGmMailBatchCommand>(), token),
                    "/gm/Wallet" => await backend.CallWalletAsync(await AuthorizedRequest<LocalGmWalletGrantCommand>(), token),
                    "/gm/WalletBatch" => await backend.CallWalletBatchAsync(await AuthorizedRequest<LocalGmWalletBatchCommand>(), token),
                    "/gm/QuestChapter" => await backend.CallQuestChapterAsync(await AuthorizedRequest<LocalGmQuestChapterCommand>(), token),
                    _ => throw new InvalidDataException()
                };
                await res.WriteAsJsonAsync(reply, token);
            }
            finally { gate.Release(); }
        }
        catch (Exception e) when (!res.HasStarted)
        {
            res.StatusCode = e is UnauthorizedAccessException ? 403 :
                e is BadHttpRequestException bad ? bad.StatusCode :
                e is System.Text.Json.JsonException or InvalidDataException ? 400 : 503;
        }
    }

    private bool Authorized(string supplied) =>
        supplied.Length == 64 && supplied.All(char.IsAsciiHexDigit) &&
        CryptographicOperations.FixedTimeEquals(key, Convert.FromHexString(supplied));

    private sealed record CharacterQuery(ushort? CharacterId);
}
