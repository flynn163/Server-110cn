using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeExtendedCargoCapacityAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, CancellationToken token)
    {
        foreach (string name in new[] { "local_entry_characters", "local_item_assets", "local_weapon_assets" })
        {
            if (!present.ContainsKey(name))
                continue;
            var current = MySqlSchemaDefinition.ForModule("local-entry").Single(t => t.Name == name);
            try
            {
                await MySqlSchemaValidator.ValidateTableAsync(db, current, token);
                continue;
            }
            catch (InvalidDataException)
            {
                var previous = MySqlSchemaDefinition.BeforeExtendedCargoCapacity.Single(t => t.Name == name);
                await MySqlSchemaValidator.ValidateTableAsync(db, previous, token);
            }

            string alter = name switch
            {
                "local_entry_characters" => """
                    ALTER TABLE local_entry_characters
                        ADD COLUMN `extended_cargo_capacity` bigint NOT NULL DEFAULT '8',
                        ADD CONSTRAINT `local_entry_characters_chk_28` CHECK ((`extended_cargo_capacity` between 8 and 264))
                    """,
                "local_item_assets" => $"""
                    ALTER TABLE local_item_assets DROP CHECK local_item_assets_chk_5,
                        ADD CONSTRAINT local_item_assets_chk_5 CHECK ({MySqlSchemaDefinition.ExtendedCargoExpandedItemLocationCheck})
                    """,
                _ => $"""
                    ALTER TABLE local_weapon_assets DROP CHECK local_weapon_assets_chk_16,
                        ADD CONSTRAINT local_weapon_assets_chk_16 CHECK (
                            (((`location` = 0) and (`slot` between 3 and 64)) or ((`location` = 3) and (`slot` in (12,24))) or
                            ((`location` = 2) and (`slot` between 0 and 263)) or ((`location` = 12) and (`slot` between 0 and 255)) or
                            {MySqlSchemaDefinition.ExtendedCargoExpandedWeaponSlotTail}))
                    """
            };
            await ExecuteAsync(db, alter, token);
            var expanded = MySqlSchemaDefinition.BeforeAccountMaterials.Single(t => t.Name == name);
            await MySqlSchemaValidator.ValidateTableAsync(db, expanded, token);
        }
    }
}
