using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

public sealed record GmWebGrantRequest(ushort CharacterId, uint TemplateId, uint Count, Guid RequestId, string SourceIdentity)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmWeiyangMailSpec? Weiyang { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sender { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Body { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint Gold { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte QualityPercent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforcement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte Forge { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte AmplificationType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ushort AmplificationValue { get; init; }

    [JsonIgnore]
    public bool IsGoldOnly => TemplateId == 0 && Count == 0 && Gold > 0 && Weiyang is null;
}
public sealed record GmWebGrantBatchRequest(GmWebGrantRequest[] Requests);
public sealed record GmWebResolveItemsRequest(uint[] Ids);

/// <summary>Loopback-only adapter. Never performs player database writes; all grants use the live owner IPC.</summary>
public static partial class GmWebCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        string root = Directory.GetCurrentDirectory(), assets = AppContext.BaseDirectory;
        string? catalogPath = null;
        int port = 17871;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--gm-web") continue;
            if (i + 1 >= args.Length) throw new ArgumentException("Missing GM web argument value");
            switch (args[i++])
            {
                case "--root": root = Path.GetFullPath(args[i]); break;
                case "--assets": assets = Path.GetFullPath(args[i]); break;
                case "--catalog": catalogPath = Path.GetFullPath(args[i]); break;
                case "--port": port = int.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("Unsupported GM web argument");
            }
        }
        if (port is < 1024 or > 65535) throw new ArgumentException("Invalid GM web port");
        using var config = EffectiveConfiguration.Load(root);
        bool client110 = config.ResourceBudget.IsClient110 || config.Settings.GetValue<bool>("Server:Client110BridgeEnabled");
        LocalFixedExpirationPolicy.DisableFixedExpirations = config.Settings.GetValue<bool>("Gameplay:DisableFixedExpirations");
        string pvf = config.PvfPath;
        var policy = new LocalGmPolicy(config.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? [],
            config.Settings.GetValue<bool>("Gameplay:OperatorGmEnabled"));
        string? storageError = null;
        string origin = $"http://127.0.0.1:{port}";
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string pvfHash = "missing";
        if (File.Exists(pvf)) { using var input = File.OpenRead(pvf); pvfHash = Convert.ToHexString(SHA256.HashData(input)); }
        GmBackend? storage;
        if (Environment.GetEnvironmentVariable("DNF_GM_TUNNEL_PORT") is { } tunnel)
        {
            storage = await GmBackend.ConnectAsync(tunnel, pvfHash);
            policy = storage.Policy;
        }
        else
        {
            try { storage = GmBackend.Local(root, config, policy); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            { storage = null; storageError = error.Message; }
        }
        LocalFixedExpirationPolicy.DisableAllItemExpirations = client110 && LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = client110;
        using var backendLifetime = storage;
        string? source = storage is null ? null : SourceIdentity(storage.DatabaseId, pvfHash);
        string? creditSource = storage is null ? null : CreditSourceIdentity(storage.DatabaseId);
        var catalog = new GmWebCatalog();
        var audit = new GmWebAuditLog(root);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseSetting("urls", origin);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 256 * 1024);
        await using var app = builder.Build();
        using var grants = new SemaphoreSlim(1, 1);
        var load = catalog.LoadAsync(pvf, config.ClientProfilePath, pvfHash, app.Lifetime.ApplicationStopping, catalogPath,
            budgetPolicy: config.ResourceBudget);
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (context.Request.Host.Value != $"127.0.0.1:{port}"
                || (context.Request.Headers.Origin.Count != 0 && context.Request.Headers.Origin != origin)
                || (context.Request.Method != "GET" && context.Request.Headers["X-GM-Token"] != token))
            { context.Response.StatusCode = 403; await context.Response.WriteAsJsonAsync(new { error = "拒绝非本机同源或缺少会话令牌的请求" }); return; }
            try { await next(context); }
            catch (Exception error) when (error is not OperationCanceledException)
            { if (!context.Response.HasStarted) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { error = error.Message }); } }
        });
        static IResult NoCacheFile(HttpContext ctx, string path, string contentType)
        {
            ctx.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            return Results.File(path, contentType);
        }
        app.MapGet("/", (HttpContext ctx) => NoCacheFile(ctx, Path.Combine(AppContext.BaseDirectory, "GmWeb", "index.html"), "text/html; charset=utf-8"));
        app.MapGet("/s9a1.js", (HttpContext ctx) => NoCacheFile(ctx, Path.Combine(AppContext.BaseDirectory, "GmWeb", "s9a1.js"), "text/javascript; charset=utf-8"));
        app.MapGet("/s9a1.css", (HttpContext ctx) => NoCacheFile(ctx, Path.Combine(AppContext.BaseDirectory, "GmWeb", "s9a1.css"), "text/css; charset=utf-8"));
        if (client110)
        {
            var web110 = Path.Combine(AppContext.BaseDirectory, "GmWeb", "110");
            app.MapGet("/gm110/", (HttpContext ctx) => NoCacheFile(ctx, Path.Combine(web110, "index.html"), "text/html; charset=utf-8"));
            foreach (string name in new[] { "vue.global.prod.js", "vue.LICENSE.txt", "desk.css", "operations.js", "desk.js" })
            {
                var type = Path.GetExtension(name) switch
                {
                    ".js" => "text/javascript; charset=utf-8",
                    ".css" => "text/css; charset=utf-8",
                    _ => "text/plain; charset=utf-8"
                };
                app.MapGet("/gm110/" + name, (HttpContext ctx) => NoCacheFile(ctx, Path.Combine(web110, name), type));
            }
        }
        foreach (string name in new[] { "style.css", "console.css" })
        {
            string file = Path.Combine(assets, name);
            app.MapGet("/" + name, () => File.Exists(file) ? Results.File(file, "text/css") : Results.NotFound());
        }
        app.MapGet("/api/s9a1/status", async (CancellationToken cancellationToken) => Results.Json(new
        {
            mode = "S9A1", clientVersion = client110 ? "110" : "100", root, databaseId = storage?.DatabaseId, pvf, sourceIdentity = source, token,
            creditSourceIdentity = creditSource,
            ready = catalog.Ready, loaded = catalog.Loaded, catalogError = catalog.Error, storageError,
            serverRunning = storage is not null && (policy.OperatorAllAccounts || policy.CanUse("local")) && await storage.RunningAsync(pvfHash, cancellationToken),
            operatorEnabled = policy.OperatorAllAccounts,
            instruction = "请选择收件角色。投递后可在游戏邮箱领取。"
        }));
        app.MapGet("/api/s9a1/characters", async (HttpContext context) =>
        {
            var roles = storage is null
                ? new CharacterDirectorySnapshot(CharacterDirectoryStatus.Unavailable, [])
                : await storage.ReadAsync(context.RequestAborted);
            return Results.Json(new { status = roles.Status.ToString(), characters = roles.Characters });
        });
        app.MapGet("/api/s9a1/items", (HttpRequest request) =>
        {
            if (!catalog.Ready) return Results.Json(new { error = catalog.Error ?? "物品索引正在加载" }, statusCode: 503);
            string q = request.Query["q"].ToString().Trim(), kind = request.Query["kind"].ToString().Trim();
            string tag = request.Query["tag"].ToString().Trim(), sub = request.Query["sub"].ToString().Trim();
            string sort = request.Query["sort"].ToString().Trim().ToLowerInvariant();
            bool realOnly = request.Query["real"].ToString() is "1" or "true";
            int Parse(string key, int fallback) => int.TryParse(request.Query[key], out int value) ? value : fallback;
            int offset = Math.Max(0, Parse("offset", 0)), limit = Math.Clamp(Parse("limit", 20), 1, 100);
            int min = Math.Max(0, Parse("minLevel", 0)), max = Math.Max(0, Parse("maxLevel", 0)), rarity = Parse("rarity", -1);
            IEnumerable<GmWebItem> query = catalog.Items.Where(row =>
                (kind.Length == 0 || row.Kind == kind)
                && (tag.Length == 0 || string.Equals(row.Tag, tag, StringComparison.OrdinalIgnoreCase))
                && (sub.Length == 0 || string.Equals(GmWebCatalog.ResolveSubType(row), sub, StringComparison.OrdinalIgnoreCase))
                && (!realOnly || !GmWebCatalog.IsPlaceholder(row))
                && (q.Length == 0 || row.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || row.ItemId.ToString().Contains(q, StringComparison.Ordinal))
                && row.Level >= min && (max <= 0 || row.Level <= max) && (rarity < 0 || row.Rarity == rarity));
            query = sort switch
            {
                "-id" => query.OrderByDescending(row => row.ItemId),
                "level" => query.OrderBy(row => row.Level).ThenBy(row => row.ItemId),
                "-level" => query.OrderByDescending(row => row.Level).ThenBy(row => row.ItemId),
                "rarity" => query.OrderBy(row => row.Rarity).ThenBy(row => row.ItemId),
                "-rarity" => query.OrderByDescending(row => row.Rarity).ThenBy(row => row.ItemId),
                "name" => query.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.ItemId),
                _ => query.OrderBy(row => row.ItemId)
            };
            var filtered = query.ToArray();
            return Results.Json(new
            {
                total = filtered.Length,
                limit,
                items = filtered.Skip(offset).Take(limit).Select(row => new
                {
                    row.ItemId, row.Name, row.Kind, row.Tag,
                    subType = GmWebCatalog.ResolveSubType(row),
                    stackLimit = GmWebCatalog.ResolveStackLimit(row),
                    row.Level, row.Rarity, row.Path,
                    placeholder = GmWebCatalog.IsPlaceholder(row),
                    mailUnsupportedReason = MailUnsupportedReason(row)
                })
            });
        });
        app.MapPost("/api/s9a1/items/resolve", (GmWebResolveItemsRequest req) =>
        {
            if (!catalog.Ready) return Results.Json(new { error = catalog.Error ?? "物品索引正在加载" }, statusCode: 503);
            if (req?.Ids is null || req.Ids.Length is 0 or > 200)
                return Results.Json(new { error = "单次最多解析 1–200 个物品 ID" }, statusCode: 400);
            var found = new List<object>(req.Ids.Length);
            var missing = new List<uint>();
            foreach (uint id in req.Ids.Distinct())
            {
                var row = catalog.FindById(id);
                if (row is null) { missing.Add(id); continue; }
                found.Add(new
                {
                    row.ItemId, row.Name, row.Kind, row.Tag,
                    subType = GmWebCatalog.ResolveSubType(row),
                    stackLimit = GmWebCatalog.ResolveStackLimit(row),
                    row.Level, row.Rarity, row.Path,
                    placeholder = GmWebCatalog.IsPlaceholder(row),
                    mailUnsupportedReason = MailUnsupportedReason(row)
                });
            }
            return Results.Json(new { items = found, missing });
        });
        MapWeiyang(app, catalog, source);
        app.MapPost("/api/s9a1/grant", async (GmWebGrantRequest request, HttpContext context) =>
        {
            if (request.CharacterId == 0 || request.RequestId == Guid.Empty
                || (!request.IsGoldOnly && (request.TemplateId <= 2 || request.Count is 0 or > 1_000_000)))
                return Results.Json(new { error = "角色、物品、数量或请求编号无效" }, statusCode: 400);
            if (storage is null)
                return DatabaseUnavailable();
            if (request.SourceIdentity != source)
                return Results.Json(new { error = "数据源已变化；请保留原请求，回到原服务端后核对" }, statusCode: 409);
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready)
                return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(row => row.CharacterId == request.CharacterId);
            if (target is null)
                return Results.Json(new { error = "角色不属于当前 S9A1 存档" }, statusCode: 400);
            if (!policy.CanOperate(target.Account))
                return Results.Json(new { error = "此账号未授权运营发放", status = "Forbidden" }, statusCode: 403);
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "此逻辑库的游戏服务端尚未就绪，请保留原请求。" }, statusCode: 503);
            GmWebItem? item = null;
            if (!request.IsGoldOnly)
            {
                if (!catalog.Ready) return Results.Json(new { error = catalog.Error ?? "索引未就绪" }, statusCode: 503);
                item = catalog.FindById(request.TemplateId);
                if (item is null || (item.Kind == "equipment" && request.Weiyang is null && request.Count != 1))
                    return Results.Json(new { error = "物品不存在，或装备数量不是一件" }, statusCode: 400);
                if (request.Weiyang is null && (item.Tag == "odd" || MailUnsupportedReason(item) is not null))
                    return Results.Json(new { error = "辟邪玉和玉荣需要先设置完整词条，请使用定制邮件入口", status = "Rejected" }, statusCode: 400);
                if (request.Weiyang is not null)
                {
                    if (!catalog.WeiyangReady)
                        return Results.Json(new { error = "当前索引未包含未央定制资料，请重新生成索引", status = "CustomizationUnavailable" }, statusCode: 503);
                    if (WeiyangRequestError(request, catalog.WeiyangTemplates) is { } invalid)
                        return Results.Json(new { error = invalid, status = "Rejected" }, statusCode: 400);
                }
            }
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条发放；请稍后重试原请求" }, statusCode: 409);
            try
            {
                FreezeRequest(root, request);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var intent = BuildMailCommand(target.Account, request);
                var reply = await storage.CallMailAsync(intent, timeout.Token);
                bool confirmed = (reply.Status is "Granted" or "Replay") && reply.ReadBack && reply.MailGrant is not null;
                bool queued = reply.Status == "Queued" && reply.ReadBack;
                string itemName = request.IsGoldOnly ? "金币邮件" : item!.Name;
                AppendMailAudit(audit, request, target, itemName, reply, confirmed);
                return confirmed || queued
                    ? Results.Json(new { success = true, queued, requestId = request.RequestId, status = reply.Status, messageId = reply.MailGrant?.MailId, itemTemplateId = request.TemplateId, request.Count, request.Gold, name = itemName, readBack = true })
                    : Results.Json(new { success = false, error = Explain(reply.Reason ?? reply.Status), status = reply.Status, requestId = request.RequestId }, statusCode: 409);
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            { return Results.Json(new { success = false, error = "发放未确认：" + error.Message + "。请确认服务端和管理页已连接，然后核对原请求。", requestId = request.RequestId }, statusCode: 503); }
            finally { grants.Release(); }
        });
        app.MapPost("/api/s9a1/grant-batch", async (GmWebGrantBatchRequest batch, HttpContext context) =>
        {
            if (batch?.Requests is null || batch.Requests.Length is 0 or > 100)
                return Results.Json(new { error = "每批请求数量必须为 1–100 条" }, statusCode: 400);
            if (storage is null)
                return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "此逻辑库的游戏服务端尚未就绪，请保留原请求。" }, statusCode: 503);
            bool needCatalog = batch.Requests.Any(r => r is not null && !r.IsGoldOnly);
            if (needCatalog && !catalog.Ready) return Results.Json(new { error = catalog.Error ?? "索引未就绪" }, statusCode: 503);
            var roles = await storage.ReadAsync(context.RequestAborted);
            if (roles.Status != CharacterDirectoryStatus.Ready)
                return DatabaseUnavailable();
            var roleById = roles.Characters.ToDictionary(row => row.CharacterId);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一批发放；请稍后重试原请求" }, statusCode: 409);
            try
            {
                var results = new object?[batch.Requests.Length];
                var pending = new List<(int Index, GmWebGrantRequest Request, LocalCharacterDirectoryEntry Target, GmWebItem? Item, LocalGmMailGrantCommand Intent)>();
                var seenIds = new HashSet<Guid>();
                for (int i = 0; i < batch.Requests.Length; i++)
                {
                    var req = batch.Requests[i];
                    if (req is null || req.CharacterId == 0 || req.RequestId == Guid.Empty
                        || (!req.IsGoldOnly && (req.TemplateId <= 2 || req.Count is 0 or > 1_000_000)))
                    { results[i] = new { success = false, error = "角色、物品、数量或请求编号无效", status = "Rejected", requestId = req?.RequestId ?? Guid.Empty }; continue; }
                    if (!seenIds.Add(req.RequestId))
                    { results[i] = new { success = false, error = "同一批次包含重复请求编号", status = "Rejected", requestId = req.RequestId }; continue; }
                    if (req.SourceIdentity != source)
                    { results[i] = new { success = false, error = "数据源已变化；请保留原请求，回到原服务端后核对", status = "SourceMismatch", requestId = req.RequestId }; continue; }
                    if (!roleById.TryGetValue(req.CharacterId, out var target))
                    { results[i] = new { success = false, error = "角色不属于当前 S9A1 存档", status = "Rejected", requestId = req.RequestId }; continue; }
                    if (!policy.CanOperate(target.Account))
                    { results[i] = new { success = false, error = "此账号未授权运营发放", status = "Forbidden", requestId = req.RequestId }; continue; }
                    GmWebItem? item = null;
                    if (!req.IsGoldOnly)
                    {
                        item = catalog.FindById(req.TemplateId);
                        if (item is null || (item.Kind == "equipment" && req.Weiyang is null && req.Count != 1))
                        { results[i] = new { success = false, error = "物品不存在，或装备数量不是一件", status = "Rejected", requestId = req.RequestId }; continue; }
                        if (req.Weiyang is null && (item.Tag == "odd" || MailUnsupportedReason(item) is not null))
                        { results[i] = new { success = false, error = "辟邪玉和玉荣需要先设置完整词条，请使用定制邮件入口", status = "Rejected", requestId = req.RequestId }; continue; }
                        if (req.Weiyang is not null)
                        {
                            if (!catalog.WeiyangReady)
                            { results[i] = new { success = false, error = "当前索引未包含未央定制资料，请重新生成索引", status = "CustomizationUnavailable", requestId = req.RequestId }; continue; }
                            if (WeiyangRequestError(req, catalog.WeiyangTemplates) is { } invalid)
                            { results[i] = new { success = false, error = invalid, status = "Rejected", requestId = req.RequestId }; continue; }
                        }
                    }
                    try { FreezeRequestCore(root, req, flushToDisk: false); }
                    catch (InvalidDataException error)
                    { results[i] = new { success = false, error = error.Message, status = "Rejected", requestId = req.RequestId }; continue; }
                    var intent = BuildMailCommand(target.Account, req);
                    pending.Add((i, req, target, item, intent));
                }
                if (pending.Count > 0)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                    timeout.CancelAfter(TimeSpan.FromSeconds(120));
                    var batchReply = await storage.CallMailBatchAsync(
                        new(pending.Select(p => p.Intent).ToArray()), timeout.Token);
                    if (batchReply.Replies is null || batchReply.Replies.Length != pending.Count)
                        throw new IOException("批量发放回执数量与请求不一致");
                    for (int k = 0; k < pending.Count; k++)
                    {
                        var (index, req, target, item, _) = pending[k];
                        var reply = batchReply.Replies[k];
                        bool confirmed = (reply.Status is "Granted" or "Replay") && reply.ReadBack && reply.MailGrant is not null;
                        bool queued = reply.Status == "Queued" && reply.ReadBack;
                        string itemName = req.IsGoldOnly ? "金币邮件" : item!.Name;
                        AppendMailAudit(audit, req, target, itemName, reply, confirmed);
                        results[index] = confirmed || queued
                            ? new { success = true, queued, requestId = req.RequestId, status = reply.Status, messageId = reply.MailGrant?.MailId, itemTemplateId = req.TemplateId, req.Count, req.Gold, name = itemName, readBack = true }
                            : new { success = false, error = Explain(reply.Reason ?? reply.Status), status = reply.Status, requestId = req.RequestId };
                    }
                }
                return Results.Json(new { results });
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            { return Results.Json(new { error = "批量发放未确认：" + error.Message + "。请确认服务端和管理页已连接，然后核对原请求。" }, statusCode: 503); }
            finally { grants.Release(); }
        });
        MapCredit(app, root, storage, creditSource, pvfHash, policy, grants, audit);
        MapQuestChapters(app, client110, storage, source, pvfHash, policy, grants, audit);
        MapAdmin(app, storage, catalog, creditSource, pvfHash, policy, grants, audit, client110);
        await app.RunAsync();
        await load;
        return 0;
    }

    private static LocalGmMailGrantCommand BuildMailCommand(string account, GmWebGrantRequest request) =>
        new(account, request.CharacterId, request.TemplateId, request.Count, request.RequestId, "S9A1 GM 工作台物品发放")
        {
            Weiyang = request.Weiyang,
            Sender = request.Sender,
            Title = request.Title,
            Body = request.Body,
            Gold = request.Gold,
            QualityPercent = request.QualityPercent,
            Reinforcement = request.Reinforcement,
            Forge = request.Forge,
            AmplificationType = request.AmplificationType,
            AmplificationValue = request.AmplificationValue
        };

    private static void AppendMailAudit(GmWebAuditLog audit, GmWebGrantRequest request, LocalCharacterDirectoryEntry target,
        string itemName, LocalGmOperatorReply reply, bool confirmed)
    {
        string summary = request.IsGoldOnly
            ? $"金币邮件 {request.Gold:N0} 金币"
            : $"{itemName} (#{request.TemplateId}) × {request.Count}"
                + (request.Reinforcement > 0 ? $" +{request.Reinforcement}" : "")
                + (request.Forge > 0 ? $" 锻{request.Forge}" : "")
                + (request.AmplificationType > 0 ? $" 增幅T{request.AmplificationType}:{request.AmplificationValue}" : "")
                + (request.QualityPercent > 0 ? $" 品级{request.QualityPercent}%" : "")
                + (request.Gold > 0 ? $" + {request.Gold:N0}金币" : "");
        string action = request.Weiyang is not null ? "WeiyangMail" : request.IsGoldOnly ? "GoldMail" : "ItemMail";
        audit.Append(new(DateTimeOffset.UtcNow, action, reply.Status, target.Account, target.CharacterId, target.Name,
            request.RequestId.ToString("D"), summary, confirmed ? $"邮件 #{reply.MailGrant?.MailId}" : reply.Reason));
    }

    internal static string SourceIdentity(Guid databaseId, string resourceHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"S9A1/MySql/v1\n{databaseId:N}\n{resourceHash}")));

    internal static string CreditSourceIdentity(Guid databaseId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"S9A1/MySql/Credit/v1\n{databaseId:N}")));

    public static string? MailUnsupportedReason(GmWebItem item) =>
        item.Kind == "equipment" && item.Path.StartsWith(LocalWeiyangOddCatalog.TemplateRoot, StringComparison.OrdinalIgnoreCase)
            ? "辟邪玉、玉荣使用云上长安专用物品结构，请通过定制邮件入口设置完整词条。"
            : null;

    private static IResult DatabaseUnavailable() =>
        Results.Json(new { error = "角色目录当前不可用，请保留原请求。", status = "DatabaseUnavailable" }, statusCode: 503);

    public static void FreezeRequest(string root, GmWebGrantRequest request) => FreezeRequestCore(root, request, flushToDisk: true);
    private static void FreezeRequestCore(string root, GmWebGrantRequest request, bool flushToDisk)
    {
        string folder = Path.Combine(root, "runtime", "gm-web", "requests");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, request.RequestId.ToString("N") + ".json");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("请求编号已绑定其他角色或参数，禁止更换输入重试");
            return;
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        if (flushToDisk) file.Flush(true);
    }
    internal static bool ServerRunning(string root, Guid databaseId, string pvfSha256)
    {
        try
        {
            using var ready = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "runtime", "next-ready.json")));
            if (!ready.RootElement.TryGetProperty("DatabaseId", out var identity) || identity.ValueKind != JsonValueKind.String ||
                !identity.TryGetGuid(out Guid current) || current != databaseId ||
                ready.RootElement.GetProperty("PvfSha256").GetString() != pvfSha256)
                return false;
            using var process = Process.GetProcessById(ready.RootElement.GetProperty("ProcessId").GetInt32());
            return !process.HasExited && Math.Abs(process.StartTime.ToUniversalTime().Ticks - ready.RootElement.GetProperty("StartedUtcTicks").GetInt64()) < TimeSpan.TicksPerSecond * 10;
        }
        catch { return false; }
    }
    private static string Explain(string reason) => reason switch
    {
        "Exactly one selected online owner is required for the target" => "目标角色未在线，或不是当前选中的角色。请在游戏中进入该角色的城镇后重试。",
        "Operator target is not available on the current account owner" => "角色当前无法安全投递，请核对原请求。",
        "Mail quantity exceeds the PVF template limit" => "数量超过物品堆叠上限；装备每封邮件只能发一件。",
        "PVF item or equipment ID is unknown or unsupported" => "服务端不支持此物品作为普通邮件附件（例如特殊装扮、宠物）。",
        "Special destination category is full" => "目标角色的护石/符文栏已满，请先清理后再发放。",
        "Rune or talisman quantity exceeds its native category capacity" => "护石单次最多发放 80 件，符文单次最多发放 240 件。",
        _ => reason
    };
}
