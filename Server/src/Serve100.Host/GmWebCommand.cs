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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GmWebCustomEpicRequest? CustomEpic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GmWebMailFinishRequest? Graduation { get; init; }

    [JsonIgnore]
    public bool IsGoldOnly => TemplateId == 0 && Count == 0 && Gold > 0 && Weiyang is null && CustomEpic is null && Graduation is null;
}
public sealed record GmWebCustomEpicRequest(ushort Option0, ushort Option1, ushort Option2, ushort Option3, int GrowthLevel);
public sealed record GmWebMailFinishRequest(uint Enchantment = 0, GmWebAmalgamationRequest? Amalgamation = null, uint[]? Emblems = null, byte EnchantUpgrade = 0);
public sealed record GmWebAmalgamationRequest(uint SourceTemplateId, byte Group, byte Option0 = 0, byte Option1 = 0, byte Option2 = 0);
public sealed record GmWebEpicTemplateInfo(ushort WornSlot, bool IsSeon, int MaxLevel, ushort[] Options,
    bool IsCustom = false, ushort[]? FixedOptions = null);
public sealed record GmWebJobBranch(int Id, string Name, bool Supported);
public sealed record GmWebJobOption(int Id, string Name, GmWebJobBranch[] Branches);
public sealed record GmWebGrantBatchRequest(GmWebGrantRequest[] Requests);
public sealed record GmWebGraduationRequest(ushort CharacterId, string? Style = null, string? DamageType = null);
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
        PvfResourceProvider? growthResources = null;
        Client110GrowthCatalog? growth110Cache = null;
        object growthGate = new();
        Client110GrowthCatalog? GrowthCatalog()
        {
            if (!config.ResourceBudget.IsClient110) return null;
            if (growth110Cache is not null) return growth110Cache;
            lock (growthGate)
            {
                if (growth110Cache is not null) return growth110Cache;
                try
                {
                    growthResources = new PvfResourceProvider(pvf, config.ClientProfilePath, sourceSha256: pvfHash,
                        stableSource: true, budgetPolicy: config.ResourceBudget);
                    growth110Cache = new Client110GrowthCatalog(growthResources, new LocalPvfItemTemplates(growthResources));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
                {
                    growthResources?.Dispose();
                    growthResources = null;
                    growth110Cache = null;
                }
            }
            return growth110Cache;
        }
        var optionLabelLock = new object();
        var optionLabels = new Dictionary<ushort, string>();
        string? ReadOptionLabel(ushort optionId)
        {
            if (optionId == 0) return null;
            lock (optionLabelLock) { if (optionLabels.TryGetValue(optionId, out var hit)) return hit; }
            var resources = growthResources;
            if (resources is null) return null;
            string? label = null;
            foreach (string folder in new[] { "common", "armor", "accessory", "special_equipment", "weapon", "proper", "proper_arbitrator" })
            {
                try
                {
                    string text = resources.ReadText($"etc/newrandomoption/newrandomoption/random/{folder}/newrandomoption_r_{optionId}.etc", 262144);
                    label = FormatOptionLabel(text);
                    if (!string.IsNullOrWhiteSpace(label)) break;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or FileNotFoundException)
                {
                }
            }
            lock (optionLabelLock) { optionLabels[optionId] = label ?? string.Empty; }
            return label;
        }
        var jobOptionsLock = new object();
        GmWebJobOption[]? jobOptionsCache = null;
        GmWebJobOption[]? ReadJobOptions()
        {
            lock (jobOptionsLock) { if (jobOptionsCache is not null) return jobOptionsCache; }
            if (GrowthCatalog() is null || growthResources is null) return null;
            var resources = growthResources;
            try
            {
                var index = resources.ReadIndex("character", resources.BudgetPolicy.MaxListBytes);
                var list = new List<GmWebJobOption>();
                foreach (var pair in index.Entries.OrderBy(p => p.Key))
                {
                    if (pair.Key < 0 || pair.Key > 16) continue;
                    string text;
                    try { text = resources.ReadText(pair.Value, resources.BudgetPolicy.MaxScriptBytes); }
                    catch (Exception error) when (error is IOException or InvalidDataException or FileNotFoundException) { continue; }
                    var section = System.Text.RegularExpressions.Regex.Match(text,
                        @"\[growtype\s+name\](.*?)(?=\[|\z)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
                    var names = System.Text.RegularExpressions.Regex.Matches(section.Success ? section.Groups[1].Value : "", @"`([^`]*)`")
                        .Select(m => m.Groups[1].Value.Trim()).ToArray();
                    string baseName = names.Length > 0 && names[0].Length > 0 ? names[0] : $"职业{pair.Key}";
                    var branches = new List<GmWebJobBranch>();
                    for (int i = 1; i <= Math.Min(5, names.Length - 1); i++)
                    {
                        string branchName = names[i];
                        bool supported = branchName.Length > 0 && !branchName.StartsWith("//", StringComparison.Ordinal)
                            && branchName is not ("未定" or "未开放") && branchName != baseName;
                        if (branchName.StartsWith("//", StringComparison.Ordinal)) branchName = "未开放";
                        branches.Add(new GmWebJobBranch(i, branchName.Length > 0 ? branchName : $"分支{i}", supported));
                    }
                    list.Add(new GmWebJobOption((int)pair.Key, baseName, branches.ToArray()));
                }
                var built = list.ToArray();
                lock (jobOptionsLock) { jobOptionsCache = built; }
                return built;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FileNotFoundException)
            {
                return null;
            }
        }
        var customEpicFlagLock = new object();
        var customEpicFlags = new Dictionary<uint, bool>();
        bool IsCustomEpicTemplate(uint templateId)
        {
            if (templateId == 0) return false;
            lock (customEpicFlagLock) { if (customEpicFlags.TryGetValue(templateId, out bool hit)) return hit; }
            var growth = GrowthCatalog();
            if (growth is null) return false;
            bool value;
            try { value = growth.IsCustomEpic(templateId); }
            catch (Exception error) when (error is IOException or InvalidDataException) { return false; }
            lock (customEpicFlagLock) { customEpicFlags[templateId] = value; }
            return value;
        }
        var growthCapableLock = new object();
        var growthCapableFlags = new Dictionary<uint, bool>();
        bool IsGrowthEpicTemplate(uint templateId)
        {
            if (templateId == 0) return false;
            lock (growthCapableLock) { if (growthCapableFlags.TryGetValue(templateId, out bool hit)) return hit; }
            var growth = GrowthCatalog();
            if (growth is null) return false;
            bool value;
            try { value = growth.InspectEquipment(templateId) is { HasGrowthOptions: true }; }
            catch (Exception error) when (error is IOException or InvalidDataException) { return false; }
            lock (growthCapableLock) { growthCapableFlags[templateId] = value; }
            return value;
        }
        var epicInfoLock = new object();
        var epicInfoCache = new Dictionary<uint, GmWebEpicTemplateInfo?>();
        GmWebEpicTemplateInfo? EpicInfo(uint templateId)
        {
            if (templateId == 0) return null;
            lock (epicInfoLock)
            {
                if (epicInfoCache.TryGetValue(templateId, out var cached)) return cached;
            }
            var growth = GrowthCatalog();
            if (growth is null) return null; // 目录尚未就绪：不要缓存空结果，下一次重试。
            GmWebEpicTemplateInfo? info = null;
            try
            {
                var template = growth.PrepareEquipmentTemplate(templateId);
                if (template is not null && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                {
                    var meta = growth.InspectEquipment(templateId);
                    if (meta is { HasGrowthOptions: true })
                    {
                        bool isSeon = template.MinimumLevel >= 110;
                        int maxLevel = growth.LevelForExp(growth.MaxExp(isSeon), isSeon);
                        if (maxLevel < 1) maxLevel = isSeon ? 40 : 80;
                        bool isCustom = growth.IsCustomEpic(templateId);
                        ushort[] pool = [];
                        if (isCustom)
                        {
                            var options = growth.ValidCustomOptions(templateId, template.WornSlot);
                            if (options.IsDefaultOrEmpty) isCustom = false;
                            else pool = options.ToArray();
                        }
                        ushort[] fixedOptions = meta.HasFixedOptions
                            ? [meta.FixedOption0, meta.FixedOption1, meta.FixedOption2, meta.FixedOption3]
                            : [];
                        info = new GmWebEpicTemplateInfo(template.WornSlot, isSeon, maxLevel, pool, isCustom, fixedOptions);
                    }
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                return null; // 临时读取失败不写缓存。
            }
            lock (epicInfoLock) { epicInfoCache[templateId] = info; }
            return info;
        }
        string? CustomEpicError(GmWebGrantRequest request, GmWebItem? item)
        {
            if (request.CustomEpic is not { } spec) return null;
            if (item is null || item.Kind != "equipment")
                return "成长史诗设置仅支持武器/装备模板";
            if (request.Weiyang is not null)
                return "成长史诗不能与未央定制同时设置";
            var info = EpicInfo(request.TemplateId);
            if (info is null)
                return "该装备不是 105/110 可成长史诗（或 PVF 目录不可用）";
            if (info.IsCustom)
            {
                if (spec.Option0 == 0 || spec.Option1 == 0 || spec.Option2 == 0 || spec.Option3 == 0)
                    return "自定义史诗需要填写 4 个词条";
                var chosen = new[] { spec.Option0, spec.Option1, spec.Option2, spec.Option3 };
                if (chosen.Distinct().Count() != 4)
                    return "4 个自定义词条不能重复";
                foreach (ushort opt in chosen)
                    if (Array.IndexOf(info.Options, opt) < 0)
                        return $"词条 {opt} 不在该装备的自定义词条池中";
            }
            if (spec.GrowthLevel < 1 || spec.GrowthLevel > info.MaxLevel)
                return $"成长等级须为 1–{info.MaxLevel}（{(info.IsSeon ? "110 仙界" : "105 史诗")}）";
            return null;
        }
        LocalGmCustomEpicMailSpec? BuildCustomEpicSpec(GmWebGrantRequest request)
        {
            if (request.CustomEpic is not { } spec) return null;
            var info = EpicInfo(request.TemplateId) ?? throw new InvalidDataException("成长史诗资料不可用");
            var growth = GrowthCatalog() ?? throw new InvalidDataException("PVF 成长目录不可用");
            ulong exp = growth.ExpForLevel(spec.GrowthLevel, info.IsSeon);
            if (exp == 0) throw new InvalidDataException("成长史诗成长等级无效");
            ushort o0, o1, o2, o3;
            if (info.IsCustom)
            {
                o0 = spec.Option0; o1 = spec.Option1; o2 = spec.Option2; o3 = spec.Option3;
            }
            else if (info.FixedOptions is { Length: 4 } fixedOptions)
            {
                o0 = fixedOptions[0]; o1 = fixedOptions[1]; o2 = fixedOptions[2]; o3 = fixedOptions[3];
            }
            else
            {
                o0 = o1 = o2 = o3 = 0;
            }
            return new LocalGmCustomEpicMailSpec(o0, o1, o2, o3, spec.GrowthLevel, exp);
        }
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
            int usableJob = Parse("usableJob", -1);
            string[] terms = q.Length == 0 ? [] : q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            static bool UsableJobMatches(GmWebItem row, int job)
                => row.Kind != "equipment" || row.UsableJobs == 0 || row.UsableJobs == ushort.MaxValue
                    || (job < 16 ? (row.UsableJobs & (1 << job)) != 0 : row.UsableJobs == ushort.MaxValue);
            IEnumerable<GmWebItem> query = catalog.Items.Where(row =>
                (kind.Length == 0 || row.Kind == kind)
                && (tag.Length == 0 || string.Equals(row.Tag, tag, StringComparison.OrdinalIgnoreCase))
                && (sub.Length == 0 || string.Equals(GmWebCatalog.ResolveSubType(row), sub, StringComparison.OrdinalIgnoreCase))
                && (!realOnly || !GmWebCatalog.IsPlaceholder(row))
                && (terms.Length == 0 || terms.All(term => row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || row.ItemId.ToString().Contains(term, StringComparison.Ordinal)))
                && (usableJob is < 0 or > 16 || UsableJobMatches(row, usableJob))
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
                    mailUnsupportedReason = MailUnsupportedReason(row),
                    customEpic = row.Kind == "equipment" && IsCustomEpicTemplate(row.ItemId),
                    growthCapable = row.Kind == "equipment" && IsGrowthEpicTemplate(row.ItemId)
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
                    mailUnsupportedReason = MailUnsupportedReason(row),
                    customEpic = row.Kind == "equipment" && IsCustomEpicTemplate(row.ItemId),
                    growthCapable = row.Kind == "equipment" && IsGrowthEpicTemplate(row.ItemId)
                });
            }
            return Results.Json(new { items = found, missing });
        });
        app.MapGet("/api/s9a1/epic-options", (HttpRequest request) =>
        {
            if (!uint.TryParse(request.Query["templateId"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint templateId) || templateId == 0)
                return Results.Json(new { error = "物品模板无效" }, statusCode: 400);
            var item = catalog.Ready ? catalog.FindById(templateId) : null;
            if (item is null) return Results.Json(new { error = "物品模板不存在或索引未就绪" }, statusCode: 404);
            if (item.Kind != "equipment") return Results.Json(new { customEpic = false, reason = "非装备模板" });
            if (GrowthCatalog() is null) return Results.Json(new { error = "PVF 成长目录尚未就绪，请稍后重试" }, statusCode: 503);
            var info = EpicInfo(templateId);
            if (info is null) return Results.Json(new { customEpic = false, growthCapable = false, reason = "该装备不是 105/110 可成长史诗" });
            var labels = new Dictionary<string, string>(info.Options.Length);
            foreach (ushort opt in info.Options)
            {
                if (ReadOptionLabel(opt) is { Length: > 0 } label) labels[opt.ToString(System.Globalization.CultureInfo.InvariantCulture)] = label;
            }
            var fixedLabels = new Dictionary<string, string>();
            if (info.FixedOptions is { Length: 4 } fixedOpts)
            {
                foreach (ushort opt in fixedOpts)
                    if (opt != 0 && ReadOptionLabel(opt) is { Length: > 0 } label)
                        fixedLabels[opt.ToString(System.Globalization.CultureInfo.InvariantCulture)] = label;
            }
            return Results.Json(new
            {
                customEpic = info.IsCustom, growthCapable = true, templateId, item.Name, item.Tag,
                isSeon = info.IsSeon, growthMin = 1, growthMax = info.MaxLevel,
                options = info.Options, optionLabels = labels,
                fixedOptions = info.FixedOptions ?? [], fixedOptionLabels = fixedLabels
            });
        });
        app.MapGet("/api/s9a1/job-options", () =>
        {
            var jobs = ReadJobOptions();
            if (jobs is null) return Results.Json(new { error = "PVF 职业目录尚未就绪，请稍后重试" }, statusCode: 503);
            return Results.Json(new { jobs });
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
                if (CustomEpicError(request, item) is { } epicError)
                    return Results.Json(new { error = epicError, status = "Rejected" }, statusCode: 400);
            }
            LocalGmCustomEpicMailSpec? customEpic;
            try { customEpic = BuildCustomEpicSpec(request); }
            catch (InvalidDataException error)
            { return Results.Json(new { error = error.Message, status = "Rejected" }, statusCode: 400); }
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条发放；请稍后重试原请求" }, statusCode: 409);
            try
            {
                FreezeRequest(root, request);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var intent = BuildMailCommand(target.Account, request, customEpic);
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
                        if (CustomEpicError(req, item) is { } epicError)
                        { results[i] = new { success = false, error = epicError, status = "Rejected", requestId = req.RequestId }; continue; }
                    }
                    LocalGmCustomEpicMailSpec? customEpic;
                    try { customEpic = BuildCustomEpicSpec(req); }
                    catch (InvalidDataException error)
                    { results[i] = new { success = false, error = error.Message, status = "Rejected", requestId = req.RequestId }; continue; }
                    try { FreezeRequestCore(root, req, flushToDisk: false); }
                    catch (InvalidDataException error)
                    { results[i] = new { success = false, error = error.Message, status = "Rejected", requestId = req.RequestId }; continue; }
                    var intent = BuildMailCommand(target.Account, req, customEpic);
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
        app.MapPost("/api/s9a1/graduation", async (GmWebGraduationRequest request, HttpContext context) =>
        {
            if (request.CharacterId == 0)
                return Results.Json(new { error = "请选择角色", status = "Rejected" }, statusCode: 400);
            if (storage is null) return DatabaseUnavailable();
            if (!await storage.RunningAsync(pvfHash, context.RequestAborted))
                return Results.Json(new { error = "游戏服务端尚未就绪" }, statusCode: 503);
            var roles = await storage.ReadAsync(context.RequestAborted, request.CharacterId);
            if (roles.Status != CharacterDirectoryStatus.Ready) return DatabaseUnavailable();
            var target = roles.Characters.SingleOrDefault(r => r.CharacterId == request.CharacterId);
            if (target is null) return Results.Json(new { error = "角色不存在" }, statusCode: 404);
            if (!policy.CanOperate(target.Account)) return Results.Json(new { error = "此账号未授权运营维护" }, statusCode: 403);
            if (!await grants.WaitAsync(0, context.RequestAborted))
                return Results.Json(new { error = "正在处理另一条运营操作，请稍候" }, statusCode: 409);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(240));
                var inspectReply = await storage.CallAdminAsync(new("inspect") { Account = target.Account, CharacterId = target.CharacterId }, timeout.Token);
                if (inspectReply.Status != "Ok" || inspectReply.Inspection is not { } info)
                    return Results.Json(new { error = inspectReply.Reason ?? "读取角色状态失败" }, statusCode: 409);
                // 先解锁辅助装备/魔法石/耳环三个槽位（任务 649/650/2636），否则毕业特殊装备无法穿戴。
                string? slotUnlock = null;
                if ((info.EquipmentSlotMask & 0x13) != 0x13)
                {
                    var maintId = Guid.NewGuid();
                    var maintReply = await storage.CallAdminAsync(new("maintenance")
                    {
                        OperationId = maintId,
                        Maintenance = new LocalGmMaintenanceCommand(target.Account, target.CharacterId,
                            LocalGmMaintenanceKind.UnlockEquipmentSlots, maintId, "一键毕业解锁装备三槽")
                    }, timeout.Token);
                    if (maintReply.Status is "Granted" or "Replay")
                        slotUnlock = maintReply.MaintenanceResult?.Summary ?? "已解锁辅助装备、魔法石、耳环三个槽位";
                    else if (maintReply.Reason?.Contains("均已解锁", StringComparison.Ordinal) == true)
                        slotUnlock = "辅助装备、魔法石、耳环三个槽位均已解锁";
                    else
                        return Results.Json(new { error = "解锁装备三槽失败：" + (maintReply.Reason ?? maintReply.Status), status = "Rejected" }, statusCode: 409);
                }
                GmGraduationKit.Plan plan;
                try { plan = GmGraduationKit.Build(info.Job, info.GrowType, info.Strength, info.Intelligence, info.Vitality, info.Spirit, request.Style, damageType: request.DamageType); }
                catch (InvalidDataException error) { return Results.Json(new { error = error.Message, status = "Rejected" }, statusCode: 400); }
                if (!catalog.Ready) return Results.Json(new { error = catalog.Error ?? "物品索引未就绪" }, statusCode: 503);
                var pending = new List<(int Index, GmWebGrantRequest Request, GmWebItem Item, LocalGmMailGrantCommand Intent)>();
                var rejected = new Dictionary<int, object>();
                var allSpecs = plan.Items.Concat(plan.BuffItems).Concat(plan.Extras).ToArray();
                for (int i = 0; i < allSpecs.Length; i++)
                {
                    var spec = allSpecs[i];
                    var item = catalog.FindById(spec.TemplateId);
                    if (item is null) { rejected[i] = new { success = false, error = $"模板 #{spec.TemplateId} 不在物品索引中", status = "Rejected", slot = spec.Slot, name = spec.Name }; continue; }
                    bool isGear = !spec.Buff && !spec.Special && spec.GrowthLevel > 0;
                    GmWebGrantRequest req;
                    if (spec.Buff)
                        req = new GmWebGrantRequest(target.CharacterId, spec.TemplateId, 1, Guid.NewGuid(), source!)
                        {
                            Sender = "毕业换装",
                            Title = $"一键毕业·换装·{spec.Slot}",
                            Body = $"增益换装：{spec.Name}（[ {plan.BuffSkill} ]）"
                                + (spec.Enchantment > 0 ? $" 已附魔#{spec.Enchantment}" : "")
                                + (spec.Emblems.Length > 0 ? $" 已镶嵌白金徽章" : ""),
                            QualityPercent = 100,
                            Graduation = new GmWebMailFinishRequest(
                                spec.Enchantment, null, spec.Emblems.Length > 0 ? spec.Emblems : null, 0)
                        };
                    else if (spec.Special)
                        req = new GmWebGrantRequest(target.CharacterId, spec.TemplateId, 1, Guid.NewGuid(), source!)
                        {
                            Sender = "毕业特色",
                            Title = $"一键毕业·{spec.Slot}",
                            Body = $"特色毕业物品：{spec.Name}（{spec.Slot}）"
                                + (spec.Emblems.Length > 0 ? $" 已镶嵌 {spec.Emblems.Length} 颗徽章" : "")
                                + (spec.Enchantment > 0 ? $" 已附魔#{spec.Enchantment}" : ""),
                            Graduation = new GmWebMailFinishRequest(
                                spec.Enchantment, null, spec.Emblems.Length > 0 ? spec.Emblems : null, spec.EnchantUpgrade)
                        };
                    else if (!isGear)
                        req = new GmWebGrantRequest(target.CharacterId, spec.TemplateId, 1, Guid.NewGuid(), source!)
                        {
                            Sender = "毕业特色",
                            Title = $"一键毕业·{spec.Slot}",
                            Body = $"称号/纹章：{spec.Name}（{spec.Slot}）" + (spec.Enchantment > 0 ? $" 已附魔宝珠#{spec.Enchantment}" : ""),
                            Graduation = new GmWebMailFinishRequest(spec.Enchantment, null, null, 0)
                        };
                    else
                        req = new GmWebGrantRequest(target.CharacterId, spec.TemplateId, 1, Guid.NewGuid(), source!)
                        {
                            Sender = "毕业装备",
                            Title = $"一键毕业·{(plan.Style == "support" ? "奶装" : "C装")}·{spec.Slot}",
                            Body = $"毕业装备：{spec.Name}（{spec.Slot}）",
                            QualityPercent = 100,
                            Reinforcement = spec.AmpLevel,
                            Forge = spec.Forge,
                            AmplificationType = spec.AmpType,
                            AmplificationValue = spec.AmpValue,
                            CustomEpic = new GmWebCustomEpicRequest(
                                spec.Options.Length > 0 ? spec.Options[0] : (ushort)0,
                                spec.Options.Length > 1 ? spec.Options[1] : (ushort)0,
                                spec.Options.Length > 2 ? spec.Options[2] : (ushort)0,
                                spec.Options.Length > 3 ? spec.Options[3] : (ushort)0,
                                spec.GrowthLevel),
                            Graduation = new GmWebMailFinishRequest(
                                spec.Enchantment,
                                new GmWebAmalgamationRequest(spec.FusionSource, spec.FusionGroup,
                                    spec.FusionOptions.Length > 0 ? spec.FusionOptions[0] : (byte)0,
                                    spec.FusionOptions.Length > 1 ? spec.FusionOptions[1] : (byte)0,
                                    spec.FusionOptions.Length > 2 ? spec.FusionOptions[2] : (byte)0),
                                spec.Emblems,
                                spec.EnchantUpgrade)
                        };
                    LocalGmCustomEpicMailSpec? customEpic = null;
                    if (isGear)
                    {
                        if (CustomEpicError(req, item) is { } epicError)
                        { rejected[i] = new { success = false, error = epicError, status = "Rejected", slot = spec.Slot, name = spec.Name }; continue; }
                        try { customEpic = BuildCustomEpicSpec(req); }
                        catch (InvalidDataException error)
                        { rejected[i] = new { success = false, error = error.Message, status = "Rejected", slot = spec.Slot, name = spec.Name }; continue; }
                    }
                    try { FreezeRequestCore(root, req, flushToDisk: false); }
                    catch (InvalidDataException error)
                    { rejected[i] = new { success = false, error = error.Message, status = "Rejected", slot = spec.Slot, name = spec.Name }; continue; }
                    pending.Add((i, req, item, BuildMailCommand(target.Account, req, customEpic)));
                }
                // 辟邪玉：史诗辟邪玉满词条（C：4×技能攻击力增幅 3.0%；奶：4×增益量 2.5%）。
                int wyIndex = allSpecs.Length;
                bool canWeiyang = catalog.WeiyangReady && catalog.WeiyangTemplates.Any(t => t.TemplateId == 400410174u);
                if (!canWeiyang)
                {
                    rejected[wyIndex] = new { success = false, error = "未央定制索引不可用，无法发放史诗辟邪玉", status = "Rejected", slot = "辟邪玉", name = "史诗辟邪玉" };
                }
                else
                {
                    var opt = plan.Style == "support"
                        ? new LocalWeiyangOddOption(13, 25, 0)
                        : new LocalWeiyangOddOption(6, 30, 0);
                    var wyReq = new GmWebGrantRequest(target.CharacterId, 400410174u, 1, Guid.NewGuid(), source!)
                    {
                        Sender = "毕业装备",
                        Title = "一键毕业·史诗辟邪玉",
                        Body = plan.Style == "support" ? "史诗辟邪玉：4×增益量 2.5%（满属性）" : "史诗辟邪玉：4×技能攻击力增幅 3.0%（满属性 12% 技攻）",
                        Weiyang = new LocalGmWeiyangMailSpec(new LocalWeiyangOddState(opt, opt, opt, opt))
                    };
                    var wyItem = catalog.FindById(400410174u);
                    var wyError = wyItem is null ? "史诗辟邪玉模板不在物品索引中" : WeiyangRequestError(wyReq, catalog.WeiyangTemplates);
                    if (wyError is not null)
                        rejected[wyIndex] = new { success = false, error = wyError, status = "Rejected", slot = "辟邪玉", name = "史诗辟邪玉" };
                    else
                    {
                        try { FreezeRequestCore(root, wyReq, flushToDisk: false); }
                        catch (InvalidDataException error)
                        { rejected[wyIndex] = new { success = false, error = error.Message, status = "Rejected", slot = "辟邪玉", name = "史诗辟邪玉" }; }
                        if (!rejected.ContainsKey(wyIndex))
                            pending.Add((wyIndex, wyReq, wyItem!, BuildMailCommand(target.Account, wyReq, null)));
                    }
                }
                var results = new object?[allSpecs.Length + 1];
                foreach (var pair in rejected) results[pair.Key] = pair.Value;
                int ok = 0;
                if (pending.Count > 0)
                {
                    var batchReply = await storage.CallMailBatchAsync(new(pending.Select(p => p.Intent).ToArray()), timeout.Token);
                    if (batchReply.Replies is null || batchReply.Replies.Length != pending.Count)
                        throw new IOException("批量发放回执数量与请求不一致");
                    for (int k = 0; k < pending.Count; k++)
                    {
                        var (index, req, item, _) = pending[k];
                        var reply = batchReply.Replies[k];
                        bool confirmed = (reply.Status is "Granted" or "Replay") && reply.ReadBack && reply.MailGrant is not null;
                        bool queued = reply.Status == "Queued" && reply.ReadBack;
                        var spec = index < allSpecs.Length ? allSpecs[index] : null;
                        AppendMailAudit(audit, req, target, item.Name, reply, confirmed);
                        if (confirmed || queued) ok++;
                        results[index] = confirmed || queued
                            ? new { success = true, queued, status = reply.Status, messageId = reply.MailGrant?.MailId, slot = spec?.Slot ?? "辟邪玉", templateId = spec?.TemplateId ?? 400410174u, name = item.Name, ampType = spec?.AmpType ?? (byte)0, ampLevel = spec?.AmpLevel ?? (byte)0, buff = spec?.Buff ?? false, readBack = true }
                            : new { success = false, error = Explain(reply.Reason ?? reply.Status), status = reply.Status, slot = spec?.Slot ?? "辟邪玉", templateId = spec?.TemplateId ?? 400410174u, name = item.Name, buff = spec?.Buff ?? false };
                    }
                }
                // 一键毕业同时补齐角色细节：收集箱、护石符文、仓库容量（失败不阻断邮件结果，只在提示里说明）。
                var autoNotes = new List<string>();
                async Task AutoAsync(LocalGmMaintenanceKind kind, string reason)
                {
                    try
                    {
                        var opId = Guid.NewGuid();
                        var reply = await storage.CallAdminAsync(new("maintenance")
                        {
                            OperationId = opId,
                            Maintenance = new LocalGmMaintenanceCommand(target.Account, target.CharacterId, kind, opId, reason)
                        }, timeout.Token);
                        if (reply.Status is "Granted" or "Replay")
                            autoNotes.Add(reply.MaintenanceResult?.Summary ?? kind.ToString());
                        else
                            autoNotes.Add((kind switch { LocalGmMaintenanceKind.FillCollectBox => "收集箱", LocalGmMaintenanceKind.FillTalismanRunes => "护石符文", LocalGmMaintenanceKind.FillStorageCapacity => "仓库容量", _ => kind.ToString() }) + "：" + (reply.Reason ?? reply.Status));
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        autoNotes.Add(kind + "：" + error.Message);
                    }
                }
                await AutoAsync(LocalGmMaintenanceKind.FillCollectBox, "一键毕业填满收集箱");
                await AutoAsync(LocalGmMaintenanceKind.FillTalismanRunes, "一键毕业满护石符文");
                await AutoAsync(LocalGmMaintenanceKind.FillStorageCapacity, "一键毕业满仓库");
                return Results.Json(new
                {
                    success = ok == allSpecs.Length + 1, style = plan.Style, styleLabel = plan.StyleLabel,
                    weapon = GmGraduationKit.WeaponLabel(plan.WeaponKey), armorType = GmGraduationKit.ArmorLabel(plan.ArmorType),
                    platinum = plan.PlatinumSkill, blueEmblem = plan.BlueEmblemLabel, buffSkill = plan.BuffSkill,
                    weiyang = plan.Style == "support" ? "史诗辟邪玉 4×增益量2.5%" : "史诗辟邪玉 4×技能攻击力增幅3.0%",
                    slotUnlock, autoNotes = autoNotes.ToArray(),
                    total = allSpecs.Length + 1, mainTotal = plan.Items.Length, buffTotal = plan.BuffItems.Length,
                    extrasTotal = plan.Extras.Length, sent = ok, results
                });
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
            { return Results.Json(new { error = "毕业装备发放未确认：" + error.Message }, statusCode: 503); }
            finally { grants.Release(); }
        });
        MapCredit(app, root, storage, creditSource, pvfHash, policy, grants, audit);
        MapQuestChapters(app, client110, storage, source, pvfHash, policy, grants, audit);
        MapAdmin(app, storage, catalog, creditSource, pvfHash, policy, grants, audit, client110);
        await app.RunAsync();
        await load;
        return 0;
    }

    private static LocalGmMailGrantCommand BuildMailCommand(string account, GmWebGrantRequest request,
        LocalGmCustomEpicMailSpec? customEpic = null) =>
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
            AmplificationValue = request.AmplificationValue,
            CustomEpic = customEpic,
            Enchantment = request.Graduation?.Enchantment ?? 0,
            EnchantUpgrade = request.Graduation?.EnchantUpgrade ?? 0,
            Amalgamation = request.Graduation?.Amalgamation is { } fusion
                ? new LocalGmAmalgamationMailSpec(fusion.SourceTemplateId, fusion.Group, fusion.Option0, fusion.Option1, fusion.Option2)
                : null,
            Emblems = request.Graduation?.Emblems is { Length: > 0 } emblems ? [.. emblems] : default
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
                + (request.CustomEpic is { } epic ? $" 自定义史诗Lv.{epic.GrowthLevel} 词条{epic.Option0}/{epic.Option1}/{epic.Option2}/{epic.Option3}" : "")
                + (request.Graduation?.Enchantment is > 0 ? $" 附魔#{request.Graduation.Enchantment}" : "")
                + (request.Graduation?.Amalgamation is { } fusion ? $" 贴膜#{fusion.SourceTemplateId}(G{fusion.Group})" : "")
                + (request.Graduation?.Emblems is { Length: > 0 } emblems ? $" 徽章{emblems.Length}颗" : "")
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
    private static string? FormatOptionLabel(string text)
    {
        foreach (string tag in new[] { "basic explain", "detail explain" })
        {
            var match = System.Text.RegularExpressions.Regex.Match(text,
                @"\[" + System.Text.RegularExpressions.Regex.Escape(tag) + @"\]\s*`([\s\S]*?)`");
            if (!match.Success) continue;
            string value = match.Groups[1].Value.Replace("%%", "%").Replace("`", "")
                .Replace("\r", " ").Replace("\n", " / ");
            value = System.Text.RegularExpressions.Regex.Replace(value, @"\s+", " ").Trim();
            if (value.Length > 48) value = value[..48] + "…";
            if (value.Length > 0) return value;
        }
        return null;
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
