using System.Diagnostics.CodeAnalysis;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Immutable version-scoped resource read budget and game-data boundary policy.
/// Keeps 100-cap defaults byte-for-byte unchanged while enabling 110CN resource limits explicitly.
/// </summary>
public sealed record ResourceBudgetPolicy(
    string ProfileName,
    int MaxListBytes,
    int MaxScriptBytes,
    string ProbeScriptPath,
    byte MaxJobId,
    ushort MaxLevel,
    string SeriaGateMapFallbackPath)
{
    public const int Default100MaxListBytes = 1024 * 1024;
    public const int Default100MaxScriptBytes = 1024 * 1024;
    public const int Default100EquipmentIndexBytes = 4 * 1024 * 1024;
    public const int Default100CommerceTextBytes = 2 * 1024 * 1024;

    public const int Client110MaxListBytes = 8 * 1024 * 1024;
    public const int Client110MaxScriptBytes = 4 * 1024 * 1024;

    /// <summary>Default 100-cap policy matching existing Serve100 admission budgets and paths.</summary>
    public static ResourceBudgetPolicy Default100 { get; } = new(
        ProfileName: "client100",
        MaxListBytes: Default100MaxListBytes,
        MaxScriptBytes: Default100MaxScriptBytes,
        ProbeScriptPath: "character/character.lst",
        MaxJobId: 15,
        MaxLevel: 100,
        SeriaGateMapFallbackPath: "map/common/(r)gate_seria.map");

    /// <summary>110CN policy accommodating 1.12 MiB stackable.lst, 2.66 MiB equipment.lst, Archer (job 16) and level 110.</summary>
    public static ResourceBudgetPolicy Client110 { get; } = new(
        ProfileName: "client110",
        MaxListBytes: Client110MaxListBytes,
        MaxScriptBytes: Client110MaxScriptBytes,
        ProbeScriptPath: "list/character.lst",
        MaxJobId: 16,
        MaxLevel: 110,
        SeriaGateMapFallbackPath: "map/common/gate_seria_0.map");

    /// <summary>Returns true when this policy targets the 110CN client profile.</summary>
    public bool IsClient110 => ProfileName.Equals("client110", StringComparison.OrdinalIgnoreCase);

    /// <summary>Commerce text budget (e.g. etc/(r)cerashop.etc and etc/iteminfo.dat).</summary>
    public int MaxCommerceTextBytes => Math.Max(MaxScriptBytes, Default100CommerceTextBytes);

    /// <summary>Distinct gift (item, model, period) variants. 110CN avatar sets alone exceed 32K.</summary>
    public int MaxGiftSpecialVariants => IsClient110 ? 65536 : 32768;

    /// <summary>
    /// Returns the commerce index read budget for a category.
    /// Preserves the 4 MiB equipment override on 100-cap and allows up to MaxListBytes on 110CN.
    /// </summary>
    public int GetCommerceIndexBudget(string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        return category.Equals("equipment", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(MaxListBytes, Default100EquipmentIndexBytes)
            : MaxListBytes;
    }

    /// <summary>Returns true when the job id is within the version profile bounds (0..MaxJobId).</summary>
    public bool IsSupportedJob(byte jobId) => jobId <= MaxJobId;

    /// <summary>Returns true when the character level is within the version profile bounds (1..MaxLevel).</summary>
    public bool IsSupportedLevel(ushort level) => level >= 1 && level <= MaxLevel;

    /// <summary>
    /// Resolves a configured version token (null/empty/"100"/"110"/"client110"/"110cn") into a policy instance.
    /// Rejects unrecognized non-empty version strings explicitly.
    /// </summary>
    public static ResourceBudgetPolicy ForVersion(string? version)
    {
        if (TryForVersion(version, out var policy))
            return policy;
        throw new ArgumentException(
            $"Unsupported resource version profile '{version}'. Expected '100' or '110'.",
            nameof(version));
    }

    /// <summary>Attempts to resolve a version token into a known resource budget policy.</summary>
    public static bool TryForVersion(string? version, [NotNullWhen(true)] out ResourceBudgetPolicy? policy)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            policy = Default100;
            return true;
        }

        switch (version.Trim().ToLowerInvariant())
        {
            case "100":
            case "100cn":
            case "client100":
            case "default":
            case "default100":
                policy = Default100;
                return true;
            case "110":
            case "110cn":
            case "client110":
                policy = Client110;
                return true;
            default:
                policy = null;
                return false;
        }
    }
}
