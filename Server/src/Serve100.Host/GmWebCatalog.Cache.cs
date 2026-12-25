using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Host;

public sealed partial class GmWebCatalog
{
    private const long MaximumCacheBytes = 256L * 1024 * 1024;
    private sealed record CatalogCache(int Version, string PvfSha256, string ProfileSha256, string SidecarSha256, GmWebItem[] Items)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public GmWebWeiyangTemplate[]? Weiyang { get; init; }
    }
    private static string Fingerprint(string? path)
    {
        if (path is null || !File.Exists(path)) return "missing";
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    private static string Sidecar(string pvf) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!, "sk.dat");
    private static void ValidateOutput(string output, string pvf, string? profile)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string? input in new[] { pvf, profile, Sidecar(pvf) })
            if (input is not null && string.Equals(Path.GetFullPath(output), Path.GetFullPath(input), comparison))
                throw new ArgumentException("GM 索引输出不能覆盖 PVF 或解码输入");
    }

    private async Task LoadCacheAsync(string path, string pvf, string? profile, string pvfSha256, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        if (input.Length > MaximumCacheBytes) throw new InvalidDataException("GM 物品索引超过 256 MiB 上限");
        var cache = await JsonSerializer.DeserializeAsync<CatalogCache>(input, cancellationToken: token)
            ?? throw new InvalidDataException("GM 物品索引为空");
        if (cache.Version != 3 || cache.PvfSha256 != pvfSha256 || cache.ProfileSha256 != Fingerprint(profile)
            || cache.SidecarSha256 != Fingerprint(Sidecar(pvf)))
            throw new InvalidDataException("GM 物品索引与当前 PVF 或解码输入不匹配，请重新生成索引");
        if (cache.Items is null || cache.Items.Length > 1_000_000 || cache.Items.Any(row => row is null
            || row.ItemId <= 2 || row.Kind is not ("equipment" or "stackable")
            || row.Name is null || row.Name.Length > 4096 || row.Tag is null || row.Tag.Length > 256
            || row.Path is null || row.Path.Length > 2048))
            throw new InvalidDataException("GM 物品索引条目无效或超过上限");
        ValidateWeiyang(cache.Weiyang, cache.Items);
        IndexItems(cache.Items);
        _weiyang = cache.Weiyang;
        Volatile.Write(ref _loaded, _items.Length);
        _ready = true;
    }

    public static Task WriteCacheAsync(string path, string pvf, string? profile, string pvfSha256,
        GmWebItem[] items, CancellationToken token, GmWebWeiyangTemplate[]? weiyang = null)
    {
        ValidateOutput(path, pvf, profile);
        ValidateWeiyang(weiyang, items);
        return WriteCacheCoreAsync(path, new CatalogCache(3, pvfSha256, Fingerprint(profile), Fingerprint(Sidecar(pvf)), items)
            { Weiyang = weiyang }, token);
    }

    private static async Task WriteCacheCoreAsync(string path, CatalogCache cache, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                owned = true;
                await JsonSerializer.SerializeAsync(output, cache, cancellationToken: token);
                if (output.Length > MaximumCacheBytes) throw new InvalidDataException("GM 物品索引超过 256 MiB 上限");
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (owned) File.Delete(temporary); }
    }

    public static async Task<int> ExportCommandAsync(string[] args)
    {
        string root = Directory.GetCurrentDirectory();
        string? output = null;
        for (int at = 0; at < args.Length; at += 2)
        {
            if (at + 1 >= args.Length) throw new ArgumentException("Expected --root and --export-gm-catalog values");
            switch (args[at])
            {
                case "--root": root = Path.GetFullPath(args[at + 1]); break;
                case "--export-gm-catalog" when output is null: output = Path.GetFullPath(args[at + 1]); break;
                default: throw new ArgumentException("Unsupported catalog export argument");
            }
        }
        if (output is null) throw new ArgumentException("Missing --export-gm-catalog output");
        using var config = EffectiveConfiguration.Load(root);
        ValidateOutput(output, config.PvfPath, config.ClientProfilePath);
        string hash = Fingerprint(config.PvfPath);
        if (hash == "missing") throw new FileNotFoundException("GM catalog requires the matching PVF");
        var identity = new CatalogCache(3, hash, Fingerprint(config.ClientProfilePath), Fingerprint(Sidecar(config.PvfPath)), []);
        var catalog = new GmWebCatalog();
        await catalog.LoadAsync(config.PvfPath, config.ClientProfilePath, hash, default, includeWeiyang: true, budgetPolicy: config.ResourceBudget);
        if (!catalog.Ready) throw new InvalidDataException(catalog.Error ?? "GM catalog failed to load");
        if (Fingerprint(config.PvfPath) != hash || Fingerprint(config.ClientProfilePath) != identity.ProfileSha256
            || Fingerprint(Sidecar(config.PvfPath)) != identity.SidecarSha256)
            throw new IOException("Resource inputs changed while building the GM catalog");
        await WriteCacheCoreAsync(output, identity with { Items = catalog.Items.ToArray(), Weiyang = catalog._weiyang }, default);
        Console.WriteLine(JsonSerializer.Serialize(new { success = true, loaded = catalog.Loaded,
            weiyangTemplates = catalog.WeiyangTemplates.Count, pvfSha256 = hash, file = output }));
        return 0;
    }
}
