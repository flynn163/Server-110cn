namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static IReadOnlyList<MySqlTableDefinition> BeforeAccountMaterials => ExtendedCargoCapacityLocalEntry.Value;
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> AccountMaterialLocalEntry = new(() =>
        BeforeAccountMaterials.Select(WithAccountMaterials).ToArray());

    private const string MaterialSlotCheck = """
        ((`slot` between 24 and 63) and (`count` between 1 and 2147483647) and (0 <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.AccountMaterialInventory') = cast(_utf8mb4'true' as json)) and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 2) and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.TemplateId') in (10341835,10341836))),false)))
        """;

    private static MySqlTableDefinition WithAccountMaterials(MySqlTableDefinition table)
    {
        if (table.Name == "local_asset_position_registry")
            return table with { CreateSql = table.CreateSql.Replace(
                "((`location` = 44) and (`slot` between 0 and 23))",
                "((`location` = 44) and (`slot` between 0 and 63))", StringComparison.Ordinal) };
        if (table.Name != "local_item_assets") return table;

        const string check = "local_item_assets_chk_11";
        string previous = AccountMaterialCheck(table, check);
        // Preserve the published collection rule in slots 0..23, including its legacy JSON handling.
        string updated = previous[..^1] + " or " + MaterialSlotCheck + ")";
        return table with { CreateSql = table.CreateSql.Replace(previous, updated, StringComparison.Ordinal) };
    }

    internal static string AccountMaterialCheck(MySqlTableDefinition table, string name)
    {
        string marker = $"CONSTRAINT `{name}` CHECK (";
        int start = table.CreateSql.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException($"Missing published check {name}");
        start += marker.Length;
        int end = table.CreateSql.IndexOf("CONSTRAINT `", start, StringComparison.Ordinal);
        if (end < 0) end = table.CreateSql.IndexOf(") ENGINE=", start, StringComparison.Ordinal);
        if (end < 0) throw new InvalidDataException($"Malformed published check {name}");
        string clause = table.CreateSql[start..end].TrimEnd().TrimEnd(',');
        if (!clause.EndsWith(')')) throw new InvalidDataException($"Malformed published check {name}");
        return clause[..^1];
    }
}
