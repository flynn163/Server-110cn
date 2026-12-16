namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaDefinition
{
    internal static MySqlTableDefinition Client110Keys {get;} = new("local_account_client110_keys", """
        CREATE TABLE `local_account_client110_keys` (
          `account` varbinary(16) NOT NULL,
          `profiles` mediumblob NOT NULL,
          PRIMARY KEY (`account`),
          CONSTRAINT `fk_client110_keys_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    internal static MySqlTableDefinition Client110Options {get;} = new("local_account_client110_options", """
        CREATE TABLE `local_account_client110_options` (
          `account` varbinary(16) NOT NULL,
          `game_options` varbinary(506) NOT NULL,
          PRIMARY KEY (`account`),
          CONSTRAINT `fk_client110_options_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
          CONSTRAINT `ck_client110_options_length` CHECK ((length(`game_options`) in (0,506)))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
}
