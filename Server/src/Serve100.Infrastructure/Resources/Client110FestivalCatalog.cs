using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Infrastructure.Resources;

public sealed record Client110FestivalEventEntry(
    ushort EventId,
    string Code,
    string Name,
    bool Enabled);

public sealed record Client110SpringPackageContent(
    uint TemplateId,
    uint Count,
    string Description = "");

public sealed record Client110SpringPackageEntry(
    uint TemplateId,
    string Name,
    string Category,
    string Description,
    ImmutableArray<Client110SpringPackageContent> Contents,
    int? Tier = null);

/// <summary>
/// 110CN 数据驱动春节活动与大礼包热配表强类型加载器（Server/Data/110CN/festival_catalog_110.json）。
/// 缺失目录或文件时安全降级为 <see cref="Empty"/>；存在文件时严格校验 schemaVersion、唯一 ID 与 2 MiB 大小上限，非法即抛 <see cref="InvalidDataException"/>。
/// </summary>
public sealed class Client110FestivalCatalog
{
    public const int SupportedSchemaVersion = 1;
    public const int MaxTableFileBytes = 2 * 1024 * 1024;
    public const string FileName = "festival_catalog_110.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private readonly ImmutableDictionary<uint, Client110SpringPackageEntry> _packagesById;
    private readonly ImmutableHashSet<byte> _collectBoxSet;
    private readonly ImmutableArray<ushort> _activeEventIds;

    public static Client110FestivalCatalog Empty { get; } = new(
        SupportedSchemaVersion,
        "client110",
        "",
        ImmutableArray<Client110FestivalEventEntry>.Empty,
        ImmutableArray<Client110SpringPackageEntry>.Empty,
        ImmutableArray<byte>.Empty,
        localTestCommandsEnabled: false);

    public int SchemaVersion { get; }
    public string Profile { get; }
    public string Description { get; }
    public ImmutableArray<Client110FestivalEventEntry> EnabledEvents { get; }
    public ImmutableArray<Client110SpringPackageEntry> SpringPackages { get; }
    public ImmutableArray<byte> CollectBoxIds { get; }
    public bool LocalTestCommandsEnabled { get; }
    public Serve100.Game.LocalContentPhase ContentPhase { get; }

    public bool IsEmpty => EnabledEvents.IsDefaultOrEmpty
        && SpringPackages.IsDefaultOrEmpty
        && CollectBoxIds.IsDefaultOrEmpty
        && !LocalTestCommandsEnabled;

    private Client110FestivalCatalog(
        int schemaVersion,
        string profile,
        string description,
        ImmutableArray<Client110FestivalEventEntry> enabledEvents,
        ImmutableArray<Client110SpringPackageEntry> springPackages,
        ImmutableArray<byte> collectBoxIds,
        bool localTestCommandsEnabled,
        ImmutableArray<Client110SeriaProduct> seriaProducts = default,
        Serve100.Game.LocalContentPhase contentPhase = Serve100.Game.LocalContentPhase.Cap110Full)
    {
        SchemaVersion = schemaVersion;
        Profile = profile;
        Description = description;
        EnabledEvents = enabledEvents;
        SpringPackages = springPackages;
        CollectBoxIds = collectBoxIds;
        LocalTestCommandsEnabled = localTestCommandsEnabled;
        ContentPhase = contentPhase;

        SeriaProducts = !seriaProducts.IsDefault && enabledEvents.Any(e => e.Enabled && e.EventId == Client110SeriaStore.EventId)
            ? seriaProducts : [];

        var packageMap = ImmutableDictionary.CreateBuilder<uint, Client110SpringPackageEntry>();
        if (!springPackages.IsDefault)
        {
            foreach (var entry in springPackages)
                packageMap[entry.TemplateId] = entry;
        }
        _packagesById = packageMap.ToImmutable();

        var boxSet = ImmutableHashSet.CreateBuilder<byte>();
        if (!collectBoxIds.IsDefault)
        {
            foreach (byte id in collectBoxIds)
                boxSet.Add(id);
        }
        _collectBoxSet = boxSet.ToImmutable();

        var activeIds = ImmutableArray.CreateBuilder<ushort>();
        if (!enabledEvents.IsDefault)
        {
            foreach (var ev in enabledEvents)
            {
                // Special shelves need the character's purchase counters. Never advertise it in the generic
                // roster/channel list before the town projector has a prepared shelf.
                if (ev.Enabled && ev.EventId is not (Client110DaphneStore.EventId or Client110SeriaStore.EventId))
                    activeIds.Add(ev.EventId);
            }
        }
        _activeEventIds = activeIds.ToImmutable();
    }

    public ImmutableArray<ushort> GetActiveEventIds() => _activeEventIds;
    public ImmutableArray<Client110SeriaProduct> SeriaProducts { get; }
    public bool DaphneEnabled => EnabledEvents.Any(ev => ev.Enabled && ev.EventId == Client110DaphneStore.EventId);

    /// <summary>按当前开放阶段裁剪活动开关（未到开放阶段的活动强制关闭，其余配置完整保留）。</summary>
    public Client110FestivalCatalog ForContentPhase(Serve100.Game.LocalContentPhase phase)
    {
        if (phase == ContentPhase && (phase == Serve100.Game.LocalContentPhase.Cap110Full || EnabledEvents.IsDefaultOrEmpty))
            return this;
        var filtered = EnabledEvents.IsDefaultOrEmpty
            ? EnabledEvents
            : EnabledEvents
                .Select(ev => ev.Enabled && !Serve100.Game.LocalContentPhaseRules.IsEventAllowed(phase, ev.EventId)
                    ? ev with { Enabled = false }
                    : ev)
                .ToImmutableArray();
        return new Client110FestivalCatalog(
            SchemaVersion,
            Profile,
            Description,
            filtered,
            SpringPackages,
            CollectBoxIds,
            LocalTestCommandsEnabled,
            SeriaProducts,
            phase);
    }

    public bool IsSpringPackageAllowed(uint templateId) => _packagesById.ContainsKey(templateId);

    public bool TryGetSpringPackage(uint templateId, [NotNullWhen(true)] out Client110SpringPackageEntry? entry)
        => _packagesById.TryGetValue(templateId, out entry);

    public bool IsCollectBoxEnabled(byte boxIndex) => _collectBoxSet.Contains(boxIndex);

    public static Client110FestivalCatalog LoadFromDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Empty;

        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
            return Empty;

        var info = new FileInfo(path);
        if (info.Length > MaxTableFileBytes)
            throw new InvalidDataException(
                $"110CN festival catalog '{FileName}' exceeds {MaxTableFileBytes} byte limit.");

        return Parse(File.ReadAllText(path));
    }

    public static Client110FestivalCatalog Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("110CN festival catalog JSON is empty.");

        FestivalCatalogDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<FestivalCatalogDto>(json, JsonOptions)
                ?? throw new InvalidDataException("110CN festival catalog JSON decoded to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("110CN festival catalog JSON is malformed.", ex);
        }

        if (dto.SchemaVersion != SupportedSchemaVersion)
            throw new InvalidDataException(
                $"Unsupported 110CN festival catalog schemaVersion '{dto.SchemaVersion}'. Expected {SupportedSchemaVersion}.");

        string profile = string.IsNullOrWhiteSpace(dto.Profile) ? "client110" : dto.Profile.Trim();
        string description = dto.Description?.Trim() ?? "";

        var events = ImmutableArray.CreateBuilder<Client110FestivalEventEntry>(dto.EnabledEvents?.Count ?? 0);
        if (dto.EnabledEvents is not null)
        {
            var seenEventIds = new HashSet<ushort>();
            var seenEventCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ev in dto.EnabledEvents)
            {
                if (ev is null)
                    throw new InvalidDataException("110CN festival enabledEvents entry cannot be null.");
                if (ev.EventId is <= 0 or > ushort.MaxValue)
                    throw new InvalidDataException($"Invalid 110CN festival eventId '{ev.EventId}'.");
                ushort eventId = (ushort)ev.EventId;
                if (!seenEventIds.Add(eventId))
                    throw new InvalidDataException($"Duplicate 110CN festival eventId '{eventId}'.");

                string code = RequireNonEmpty(ev.Code, "enabledEvents.code");
                if (!seenEventCodes.Add(code))
                    throw new InvalidDataException($"Duplicate 110CN festival event code '{code}'.");

                string name = RequireNonEmpty(ev.Name, "enabledEvents.name");
                events.Add(new Client110FestivalEventEntry(eventId, code, name, ev.Enabled));
            }
        }

        var packages = ImmutableArray.CreateBuilder<Client110SpringPackageEntry>(dto.SpringPackages?.Count ?? 0);
        if (dto.SpringPackages is not null)
        {
            var seenTemplates = new HashSet<uint>();
            foreach (var pkg in dto.SpringPackages)
            {
                if (pkg is null)
                    throw new InvalidDataException("110CN festival springPackages entry cannot be null.");
                if (pkg.TemplateId is 0 or uint.MaxValue)
                    throw new InvalidDataException($"Invalid 110CN spring package templateId '{pkg.TemplateId}'.");
                if (!seenTemplates.Add(pkg.TemplateId))
                    throw new InvalidDataException($"Duplicate 110CN spring package templateId '{pkg.TemplateId}'.");
                if (pkg.Tier is < 1)
                    throw new InvalidDataException($"Invalid 110CN spring package tier '{pkg.Tier}' for template '{pkg.TemplateId}'.");

                string name = RequireNonEmpty(pkg.Name, "springPackages.name");
                string category = RequireNonEmpty(pkg.Category, "springPackages.category");
                string pkgDesc = RequireNonEmpty(pkg.Description, "springPackages.description");

                var contents = ImmutableArray.CreateBuilder<Client110SpringPackageContent>(pkg.Contents?.Count ?? 0);
                if (pkg.Contents is not null)
                {
                    foreach (var item in pkg.Contents)
                    {
                        if (item is null)
                            throw new InvalidDataException($"Null content entry in 110CN spring package '{pkg.TemplateId}'.");
                        if (item.TemplateId is 0 or uint.MaxValue || item.Count == 0)
                            throw new InvalidDataException(
                                $"Invalid content ({item.TemplateId} x {item.Count}) in 110CN spring package '{pkg.TemplateId}'.");
                        contents.Add(new Client110SpringPackageContent(
                            item.TemplateId,
                            item.Count,
                            item.Description?.Trim() ?? ""));
                    }
                }

                packages.Add(new Client110SpringPackageEntry(
                    pkg.TemplateId,
                    name,
                    category,
                    pkgDesc,
                    contents.MoveToImmutable(),
                    pkg.Tier));
            }
        }

        var collectBoxes = ImmutableArray.CreateBuilder<byte>(dto.CollectBoxIds?.Count ?? 0);
        if (dto.CollectBoxIds is not null)
        {
            var seenBoxes = new HashSet<byte>();
            foreach (int rawBoxId in dto.CollectBoxIds)
            {
                if (rawBoxId is <= 0 or > byte.MaxValue)
                    throw new InvalidDataException($"Invalid 110CN collectBoxId '{rawBoxId}'. Expected 1..255.");
                byte boxId = (byte)rawBoxId;
                if (!seenBoxes.Add(boxId))
                    throw new InvalidDataException($"Duplicate 110CN collectBoxId '{boxId}'.");
                collectBoxes.Add(boxId);
            }
        }

        bool localTestCommandsEnabled = dto.LocalTestCommandsEnabled ?? false;

        return new Client110FestivalCatalog(
            dto.SchemaVersion,
            profile,
            description,
            events.MoveToImmutable(),
            packages.MoveToImmutable(),
            collectBoxes.MoveToImmutable(),
            localTestCommandsEnabled,
            Client110SeriaStore.Validate(dto.SeriaSpecialShop));
    }

    private static string RequireNonEmpty(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException($"110CN festival catalog field '{fieldName}' must be non-empty.");
        return value.Trim();
    }

    private sealed class FestivalCatalogDto
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
        [JsonPropertyName("profile")] public string? Profile { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("enabledEvents")] public List<FestivalEventEntryDto?>? EnabledEvents { get; set; }
        [JsonPropertyName("springPackages")] public List<SpringPackageEntryDto?>? SpringPackages { get; set; }
        [JsonPropertyName("collectBoxIds")] public List<int>? CollectBoxIds { get; set; }
        [JsonPropertyName("seriaSpecialShop")] public List<Client110SeriaProduct?>? SeriaSpecialShop { get; set; }
        [JsonPropertyName("localTestCommandsEnabled")] public bool? LocalTestCommandsEnabled { get; set; }
    }

    private sealed class FestivalEventEntryDto
    {
        [JsonPropertyName("eventId")] public int EventId { get; set; }
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    }

    private sealed class SpringPackageEntryDto
    {
        [JsonPropertyName("templateId")] public uint TemplateId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("category")] public string? Category { get; set; }
        [JsonPropertyName("tier")] public int? Tier { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("contents")] public List<SpringPackageContentDto?>? Contents { get; set; }
    }

    private sealed class SpringPackageContentDto
    {
        [JsonPropertyName("templateId")] public uint TemplateId { get; set; }
        [JsonPropertyName("count")] public uint Count { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
    }
}
