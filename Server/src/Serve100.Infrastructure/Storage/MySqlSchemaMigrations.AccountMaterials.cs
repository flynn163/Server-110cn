using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeAccountMaterialsAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present, bool deferEarlierLayouts, CancellationToken token)
    {
        foreach (var (name, check) in new[] {
            ("local_item_assets", "local_item_assets_chk_11"),
            ("local_asset_position_registry", "local_asset_position_registry_chk_2") })
        {
            if (!present.ContainsKey(name)) continue;
            var current = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == name);
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
                continue;
            }
            catch (InvalidDataException)
            {
                var previous = MySqlSchemaDefinition.BeforeAccountMaterials.Single(t => t.Name == name);
                try { await MySqlSchemaValidator.ValidateTableAsync(db, previous, token); }
                catch (InvalidDataException) when (deferEarlierLayouts) { continue; }
            }
            // Both constraints are replaced in their own atomic ALTER. A retry accepts either exact table layout.
            string expression = MySqlSchemaDefinition.AccountMaterialCheck(current, check);
            await ExecuteAsync(db, $"ALTER TABLE `{name}` DROP CHECK `{check}`, ADD CONSTRAINT `{check}` CHECK ({expression})", token);
            await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
        }
    }
}
