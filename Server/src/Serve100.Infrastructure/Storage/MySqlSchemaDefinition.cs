namespace Serve100.Infrastructure.Storage;

// CreateSql is also the expected canonical MySQL 8.4 SHOW CREATE TABLE definition.
// Freeze these definitions once published. A later version adds its own step.
internal sealed record MySqlTableDefinition(string Name, string CreateSql);

internal static partial class MySqlSchemaDefinition
{
    public static IReadOnlyList<MySqlTableDefinition> ForModule(string module) => module switch
    {
        "foundation" => Foundation,
        "counter" => Counter,
        "adjustment" => Adjustment,
        "local-entry" => AccountMaterialLocalEntry.Value,
        CloudAccountSchema.Module => CloudAuthentication,
        _ => throw new ArgumentOutOfRangeException(nameof(module), "Unknown MySQL schema module.")
    };

    internal static readonly MySqlTableDefinition RentalBalance = new("local_rental_balance", """
        CREATE TABLE `local_rental_balance` (
          `account` varbinary(16) NOT NULL,
          `points` int NOT NULL,
          PRIMARY KEY (`account`),
          CONSTRAINT `fk_rental_balance_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
          CONSTRAINT `rental_balance_chk_1` CHECK ((`points` between 0 and 400))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    internal static readonly MySqlTableDefinition ReceiptArchive = new("local_character_receipt_archives", """
        CREATE TABLE `local_character_receipt_archives` (
          `character_id` bigint NOT NULL,
          `archive_no` bigint NOT NULL,
          `created_at` bigint NOT NULL,
          `block_count` int NOT NULL,
          `payload_sha256` binary(32) NOT NULL,
          `payload_gzip` longblob NOT NULL,
          PRIMARY KEY (`character_id`,`archive_no`),
          KEY `next_receipt_archive_expiry` (`created_at`),
          CONSTRAINT `fk_receipt_archive_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE,
          CONSTRAINT `ck_receipt_archive_count` CHECK ((`block_count` > 0)),
          CONSTRAINT `ck_receipt_archive_number` CHECK ((`archive_no` > 0)),
          CONSTRAINT `ck_receipt_archive_payload` CHECK ((length(`payload_gzip`) > 0))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    private static readonly Lazy<IReadOnlyList<MySqlTableDefinition>> RentalLocalEntry=new(BuildLocalEntry);
    private static IReadOnlyList<MySqlTableDefinition> BuildLocalEntry()
        =>RaidLocalEntry.Append(RentalBalance).Append(ReceiptArchive).Append(QuickChat).Concat(Format5Tables).Append(AssetIdentityLookup)
            .Append(MailboxRows).Concat(AuctionIndexTables).Append(InventoryAudit).Append(Client110Options).Append(Client110Keys).ToArray();
    internal static MySqlTableDefinition[] Format5Tables=>[Adventure,GuildApplications];

    private static readonly IReadOnlyList<MySqlTableDefinition> CloudAuthentication =
        Array.AsReadOnly<MySqlTableDefinition>([new(CloudAccountSchema.TableName, CloudAccountSchema.CreateSql)]);

    private static readonly IReadOnlyList<MySqlTableDefinition> Foundation = Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("foundation_key_buckets", """
            CREATE TABLE `foundation_key_buckets` (
              `key_hash` binary(32) NOT NULL,
              PRIMARY KEY (`key_hash`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("foundation_state", """
            CREATE TABLE `foundation_state` (
              `key_hash` binary(32) NOT NULL,
              `ordinal` bigint NOT NULL,
              `key` longblob NOT NULL,
              `value` longblob NOT NULL,
              PRIMARY KEY (`key_hash`,`ordinal`),
              CONSTRAINT `fk_foundation_state_bucket` FOREIGN KEY (`key_hash`) REFERENCES `foundation_key_buckets` (`key_hash`),
              CONSTRAINT `ck_foundation_state_key` CHECK ((length(`key`) > 0)),
              CONSTRAINT `ck_foundation_state_ordinal` CHECK ((`ordinal` > 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);

    private static readonly IReadOnlyList<MySqlTableDefinition> Counter = Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("test_counter_state", """
            CREATE TABLE `test_counter_state` (
              `id` bigint NOT NULL,
              `value` bigint NOT NULL,
              `revision` bigint NOT NULL,
              `last_request` bigint NOT NULL,
              `last_delta` int NOT NULL,
              `epoch` bigint NOT NULL,
              `owner` varbinary(32) NOT NULL,
              PRIMARY KEY (`id`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("test_counter_commits", """
            CREATE TABLE `test_counter_commits` (
              `counter_id` bigint NOT NULL,
              `revision` bigint NOT NULL,
              `request_id` bigint NOT NULL,
              `delta` int NOT NULL,
              `value` bigint NOT NULL,
              PRIMARY KEY (`counter_id`,`revision`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);

    private static readonly IReadOnlyList<MySqlTableDefinition> Adjustment = Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("test_adjustment_state", """
            CREATE TABLE `test_adjustment_state` (
              `counter_id` bigint NOT NULL,
              `total_applied` bigint NOT NULL,
              `operations` bigint NOT NULL,
              `last_value` bigint NOT NULL,
              `last_revision` bigint NOT NULL,
              PRIMARY KEY (`counter_id`),
              CONSTRAINT `fk_test_adjustment_counter` FOREIGN KEY (`counter_id`) REFERENCES `test_counter_state` (`id`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);

    // The prepared writer creates the character and receipt row together. The old receipts_json
    // column is an import compatibility field; business writes target local_character_receipts.
    // The asset writer claims registry keys for relational rows and reserved gameplay assets and
    // checks that no staged location 255 survives commit. The fate writer validates full receipt
    // proof and calendar date and exposes append-only operations. The old weapon view is offline-only.
    private static readonly IReadOnlyList<MySqlTableDefinition> LocalEntry = Array.AsReadOnly<MySqlTableDefinition>(
    [
        new("local_entry_accounts", """
            CREATE TABLE `local_entry_accounts` (
              `account` varbinary(16) NOT NULL,
              `owner` varbinary(32) DEFAULT NULL,
              `epoch` bigint NOT NULL DEFAULT '0',
              `phase` bigint NOT NULL,
              `selected_id` bigint DEFAULT NULL,
              `cera` bigint NOT NULL DEFAULT '0',
              `asset_revision` bigint NOT NULL DEFAULT '0',
              `cargo_capacity` bigint NOT NULL DEFAULT '0',
              `game_options` varbinary(372) NOT NULL DEFAULT '',
              `treasure_gauge` bigint NOT NULL DEFAULT '0',
              `oculus_guide_bindings_json` longblob NOT NULL DEFAULT (0x5b5d),
              `unique_avatar_gauge` bigint NOT NULL DEFAULT '0',
              `character_slot_expansion` bigint NOT NULL DEFAULT '0',
              `cargo_gold` bigint NOT NULL DEFAULT '0',
              `hotkeys` varbinary(1399) NOT NULL DEFAULT '',
              PRIMARY KEY (`account`),
              CONSTRAINT `local_entry_accounts_chk_1` CHECK ((`account` = _utf8mb4'local')),
              CONSTRAINT `local_entry_accounts_chk_10` CHECK ((`unique_avatar_gauge` between 0 and 1000)),
              CONSTRAINT `local_entry_accounts_chk_11` CHECK ((`character_slot_expansion` between 0 and 68)),
              CONSTRAINT `local_entry_accounts_chk_12` CHECK ((`cargo_gold` between 0 and 2147483647)),
              CONSTRAINT `local_entry_accounts_chk_2` CHECK ((`epoch` >= 0)),
              CONSTRAINT `local_entry_accounts_chk_3` CHECK ((`phase` between 0 and 5)),
              CONSTRAINT `local_entry_accounts_chk_4` CHECK ((`cera` >= 0)),
              CONSTRAINT `local_entry_accounts_chk_5` CHECK ((`asset_revision` >= 0)),
              CONSTRAINT `local_entry_accounts_chk_6` CHECK ((`cargo_capacity` between 0 and 256)),
              CONSTRAINT `local_entry_accounts_chk_7` CHECK ((length(`game_options`) in (0,372))),
              CONSTRAINT `local_entry_accounts_chk_8` CHECK ((`treasure_gauge` between 0 and 2147483647)),
              CONSTRAINT `local_entry_accounts_chk_9` CHECK (json_valid(convert(`oculus_guide_bindings_json` using utf8mb4)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_entry_characters", """
            CREATE TABLE `local_entry_characters` (
              `id` bigint NOT NULL,
              `account` varbinary(16) NOT NULL,
              `storage_slot` bigint NOT NULL,
              `name` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
              `name_key` varbinary(120) NOT NULL,
              `job` bigint NOT NULL,
              `level` bigint NOT NULL,
              `created` bigint NOT NULL,
              `revision` bigint NOT NULL,
              `stats_json` longblob NOT NULL,
              `resource_hash` varbinary(64) NOT NULL,
              `town` bigint NOT NULL,
              `area` bigint NOT NULL,
              `x` bigint NOT NULL,
              `y` bigint NOT NULL,
              `direction` bigint NOT NULL,
              `state` bigint NOT NULL,
              `wire_tail` bigint NOT NULL,
              `return_town` bigint DEFAULT NULL,
              `return_area` bigint DEFAULT NULL,
              `return_x` bigint DEFAULT NULL,
              `return_y` bigint DEFAULT NULL,
              `return_direction` bigint DEFAULT NULL,
              `gold` bigint NOT NULL DEFAULT '0',
              `coin` bigint NOT NULL DEFAULT '0',
              `personal_capacity` bigint NOT NULL DEFAULT '152',
              `gameplay_json` longblob NOT NULL DEFAULT (0x7b7d),
              `receipts_json` longblob NOT NULL DEFAULT (0x7b7d),
              `bag_expansion` bigint NOT NULL DEFAULT '24',
              `personal_capacity_100` bigint NOT NULL DEFAULT '152',
              PRIMARY KEY (`id`),
              UNIQUE KEY `next_character_account_slot` (`account`,`storage_slot`),
              UNIQUE KEY `next_character_account_name` (`account`,`name_key`),
              CONSTRAINT `fk_character_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_entry_characters_chk_1` CHECK ((`id` between 1 and 65535)),
              CONSTRAINT `local_entry_characters_chk_10` CHECK ((`area` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_11` CHECK ((`x` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_12` CHECK ((`y` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_13` CHECK ((`direction` between 0 and 7)),
              CONSTRAINT `local_entry_characters_chk_14` CHECK ((`state` between 0 and 255)),
              CONSTRAINT `local_entry_characters_chk_15` CHECK ((`wire_tail` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_16` CHECK ((`return_town` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_17` CHECK ((`return_area` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_18` CHECK ((`return_x` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_19` CHECK ((`return_y` between 0 and 65535)),
              CONSTRAINT `local_entry_characters_chk_2` CHECK ((`storage_slot` between 0 and 99)),
              CONSTRAINT `local_entry_characters_chk_20` CHECK ((`return_direction` between 0 and 7)),
              CONSTRAINT `local_entry_characters_chk_21` CHECK ((`gold` between 0 and 4294967295)),
              CONSTRAINT `local_entry_characters_chk_22` CHECK ((`coin` between 0 and 4294967295)),
              CONSTRAINT `local_entry_characters_chk_23` CHECK ((`personal_capacity` between 0 and 152)),
              CONSTRAINT `local_entry_characters_chk_24` CHECK (json_valid(convert(`gameplay_json` using utf8mb4))),
              CONSTRAINT `local_entry_characters_chk_25` CHECK (json_valid(convert(`receipts_json` using utf8mb4))),
              CONSTRAINT `local_entry_characters_chk_26` CHECK ((`bag_expansion` in (0,8,16,24))),
              CONSTRAINT `local_entry_characters_chk_27` CHECK ((`personal_capacity_100` between 0 and 264)),
              CONSTRAINT `local_entry_characters_chk_3` CHECK ((char_length(`name`) between 2 and 30)),
              CONSTRAINT `local_entry_characters_chk_4` CHECK ((`job` between 0 and 15)),
              CONSTRAINT `local_entry_characters_chk_5` CHECK ((`level` between 1 and 255)),
              CONSTRAINT `local_entry_characters_chk_6` CHECK ((`created` between 0 and 4294967295)),
              CONSTRAINT `local_entry_characters_chk_7` CHECK ((`revision` >= 0)),
              CONSTRAINT `local_entry_characters_chk_8` CHECK (regexp_like(convert(`resource_hash` using
                ascii),_utf8mb4'^[0-9A-Fa-f]{64}$',_utf8mb4'c')),
              CONSTRAINT `local_entry_characters_chk_9` CHECK ((`town` between 0 and 65535))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_character_id_sequence", """
            CREATE TABLE `local_character_id_sequence` (
              `account` varbinary(16) NOT NULL,
              `high_water` bigint NOT NULL,
              PRIMARY KEY (`account`),
              CONSTRAINT `fk_character_sequence_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_character_id_sequence_chk_1` CHECK ((`high_water` between 0 and 65535))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_character_receipts", """
            CREATE TABLE `local_character_receipts` (
              `character_id` bigint NOT NULL,
              `receipts_json` longblob NOT NULL DEFAULT (0x7b7d),
              `receipts_length` bigint unsigned GENERATED ALWAYS AS (length(`receipts_json`)) STORED,
              `receipts_sha256` binary(32) GENERATED ALWAYS AS (unhex(sha2(`receipts_json`,256))) STORED,
              `append_format` tinyint NOT NULL DEFAULT '2',
              `generation_format` tinyint NOT NULL DEFAULT '2',
              PRIMARY KEY (`character_id`),
              CONSTRAINT `fk_character_receipts_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters`
                (`id`),
              CONSTRAINT `local_character_receipts_chk_1` CHECK (json_valid(convert(`receipts_json` using utf8mb4))),
              CONSTRAINT `local_character_receipts_chk_2` CHECK ((`append_format` = 2)),
              CONSTRAINT `local_character_receipts_chk_3` CHECK ((`generation_format` = 2))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_character_receipt_appends", """
            CREATE TABLE `local_character_receipt_appends` (
              `character_id` bigint NOT NULL,
              `append_no` int NOT NULL,
              `receipts_json` longblob NOT NULL,
              `receipts_length` bigint unsigned GENERATED ALWAYS AS (length(`receipts_json`)) STORED,
              `receipts_sha256` binary(32) GENERATED ALWAYS AS (unhex(sha2(`receipts_json`,256))) STORED,
              `insert_generation` binary(32) NOT NULL DEFAULT '\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0',
              PRIMARY KEY (`character_id`,`append_no`),
              CONSTRAINT `fk_receipt_appends_base` FOREIGN KEY (`character_id`) REFERENCES `local_character_receipts` (`character_id`),
              CONSTRAINT `ck_receipt_appends_json` CHECK (json_valid(convert(`receipts_json` using utf8mb4))),
              CONSTRAINT `ck_receipt_appends_number` CHECK ((`append_no` > 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_character_receipt_generations", """
            CREATE TABLE `local_character_receipt_generations` (
              `character_id` bigint NOT NULL,
              `receipt_generation` binary(32) NOT NULL,
              `prefix_generation` binary(32) NOT NULL DEFAULT '\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0',
              PRIMARY KEY (`character_id`),
              CONSTRAINT `fk_receipt_generation_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`) ON DELETE CASCADE
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_asset_sequences", """
            CREATE TABLE `local_asset_sequences` (
              `name` varbinary(16) NOT NULL,
              `next` bigint NOT NULL,
              PRIMARY KEY (`name`),
              CONSTRAINT `local_asset_sequences_chk_1` CHECK ((`name` = _utf8mb4'pet_serial')),
              CONSTRAINT `local_asset_sequences_chk_2` CHECK ((`next` between 1 and 4294967296))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_asset_uid_registry", """
            CREATE TABLE `local_asset_uid_registry` (
              `uid` binary(16) NOT NULL,
              PRIMARY KEY (`uid`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_asset_position_registry", """
            CREATE TABLE `local_asset_position_registry` (
              `account` varbinary(16) NOT NULL,
              `location` bigint NOT NULL,
              `slot` bigint NOT NULL,
              PRIMARY KEY (`account`,`location`,`slot`),
              CONSTRAINT `fk_asset_position_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_asset_position_registry_chk_1` CHECK ((`location` in (12,44,45))),
              CONSTRAINT `local_asset_position_registry_chk_2` CHECK ((((`location` = 12) and (`slot` between 0 and 255)) or
                ((`location` = 44) and (`slot` between 0 and 23)) or ((`location` = 45) and (`slot` between 0 and 49))))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_account_battle_pass", """
            CREATE TABLE `local_account_battle_pass` (
              `account` varbinary(16) NOT NULL,
              `state_json` longblob NOT NULL,
              PRIMARY KEY (`account`),
              CONSTRAINT `fk_battle_pass_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_account_battle_pass_chk_1` CHECK (json_valid(convert(`state_json` using utf8mb4)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_account_character_services", """
            CREATE TABLE `local_account_character_services` (
              `account` varbinary(16) NOT NULL,
              `slot` bigint NOT NULL,
              `expires_at` bigint NOT NULL,
              PRIMARY KEY (`account`,`slot`),
              CONSTRAINT `fk_character_services_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_account_character_services_chk_1` CHECK ((`slot` between 0 and 7)),
              CONSTRAINT `local_account_character_services_chk_2` CHECK ((`expires_at` between 1 and 4294967295))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_account_premium", """
            CREATE TABLE `local_account_premium` (
              `account` varbinary(16) NOT NULL,
              `premium_type` bigint NOT NULL,
              `expires_at` bigint NOT NULL,
              PRIMARY KEY (`account`,`premium_type`),
              CONSTRAINT `fk_premium_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_account_premium_chk_1` CHECK ((`premium_type` in (22,27,84,97))),
              CONSTRAINT `local_account_premium_chk_2` CHECK ((`expires_at` between 1 and 253402300799))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_cash_purchases", """
            CREATE TABLE `local_cash_purchases` (
              `account` varbinary(16) NOT NULL,
              `restriction_id` bigint NOT NULL,
              `period_start` bigint NOT NULL,
              `count` bigint NOT NULL,
              PRIMARY KEY (`account`,`restriction_id`,`period_start`),
              CONSTRAINT `fk_cash_purchases_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_cash_purchases_chk_1` CHECK ((`restriction_id` between 1 and 4294967295)),
              CONSTRAINT `local_cash_purchases_chk_2` CHECK ((`period_start` >= 0)),
              CONSTRAINT `local_cash_purchases_chk_3` CHECK ((`count` between 1 and 4294967295))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_fate_exchange_purchases", """
            CREATE TABLE `local_fate_exchange_purchases` (
              `account` varbinary(16) NOT NULL,
              `event_id` bigint NOT NULL,
              `product_id` bigint NOT NULL,
              `period` bigint NOT NULL,
              `period_key` varbinary(8) NOT NULL,
              `purchased` bigint NOT NULL,
              `buyer_character_id` bigint NOT NULL,
              `account_revision` bigint NOT NULL,
              `character_revision` bigint NOT NULL,
              `receipt_key` varbinary(256) NOT NULL,
              `receipt_input_json` longblob NOT NULL,
              `receipt_result_json` longblob NOT NULL,
              `receipt_grants_json` longblob NOT NULL,
              PRIMARY KEY (`account`,`event_id`,`product_id`,`period`,`period_key`),
              UNIQUE KEY `next_fate_account_revision` (`account`,`account_revision`),
              UNIQUE KEY `next_fate_receipt_key` (`account`,`receipt_key`),
              CONSTRAINT `fk_fate_exchange_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `ck_fate_date` CHECK ((coalesce(((`period` = 0) or ((cast(substr(`period_key`,5,2) as unsigned) between 1 and
                12) and (cast(right(`period_key`,2) as unsigned) between 1 and (case cast(substr(`period_key`,5,2) as unsigned) when 2
                then (28 + (((cast(left(`period_key`,4) as unsigned) % 4) = 0) and (((cast(left(`period_key`,4) as unsigned) % 100) <>
                0) or ((cast(left(`period_key`,4) as unsigned) % 400) = 0)))) when 4 then 30 when 6 then 30 when 9 then 30 when 11 then
                30 else 31 end)))),0) = 1)),
              CONSTRAINT `ck_fate_grants` CHECK ((coalesce(((json_type(json_extract(convert(`receipt_grants_json` using
                utf8mb4),_utf8mb4'$[0]')) = _utf8mb4'OBJECT') and (json_type(json_extract(convert(`receipt_grants_json` using
                utf8mb4),_utf8mb4'$[0].InstanceId')) = _utf8mb4'STRING') and
                (char_length(json_unquote(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].InstanceId'))) = 36)
                and regexp_like(json_unquote(json_extract(convert(`receipt_grants_json` using
                utf8mb4),_utf8mb4'$[0].InstanceId')),_utf8mb4'^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$',_utf8mb4'c') and
                (cast(json_unquote(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].InstanceId')) as char
                charset binary) <> _utf8mb4'00000000-0000-0000-0000-000000000000') and
                (json_type(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].TemplateId')) = _utf8mb4'INTEGER')
                and (json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].TemplateId') = `product_id`) and
                (json_type(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Location')) = _utf8mb4'INTEGER') and
                (json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Location') = 0) and
                (json_type(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Slot')) = _utf8mb4'INTEGER') and
                ((json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Slot') between 3 and 8) or
                (json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Slot') between 65 and 120)) and
                (json_type(json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Granted')) = _utf8mb4'INTEGER') and
                (json_extract(convert(`receipt_grants_json` using utf8mb4),_utf8mb4'$[0].Granted') = 1)),0) = 1)),
              CONSTRAINT `ck_fate_input` CHECK ((coalesce(((json_type(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product')) = _utf8mb4'OBJECT') and (json_type(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material')) = _utf8mb4'OBJECT') and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.TemplateId') = `product_id`) and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.Kind') = 2) and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.FirstBagSlot') = 65) and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.LastBagSlot') = 120) and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material.TemplateId') = 490023498) and (json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material.Kind') = 2) and (cast(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material.AccountCommonInventory')) as char charset binary) = _utf8mb4'true') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Material.AccountCommonInventory'))
                = _utf8mb4'BOOLEAN') and (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Period'))
                = _utf8mb4'INTEGER') and (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Period') =
                `period`) and (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Cost')) =
                _utf8mb4'INTEGER') and (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Cost') = (case
                `product_id` when 490023504 then 300 when 490023506 then 15 when 490023507 then 60 when 490023509 then 200 when
                490023510 then 20 when 490023514 then 200 when 490023515 then 30 end)) and
                (cast(json_unquote(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.SourceExpiration')) as
                char charset binary) = _utf8mb4'2030-11-11 06:00:00') and (json_type(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.PeriodKey')) = _utf8mb4'STRING') and (cast(json_unquote(json_extract(convert(`receipt_input_json`
                using utf8mb4),_utf8mb4'$.PeriodKey')) as char charset binary) = `period_key`) and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.PlannedAt')) = _utf8mb4'INTEGER') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.ResourceHash')) = _utf8mb4'STRING') and
                (char_length(json_unquote(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.ResourceHash'))) = 64)
                and regexp_like(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.ResourceHash')),_utf8mb4'^[0-9a-fA-F]{64}$',_utf8mb4'c') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Product.ResourceHash')) =
                _utf8mb4'STRING') and (char_length(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.ResourceHash'))) = 64) and
                regexp_like(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Product.ResourceHash')),_utf8mb4'^[0-9a-fA-F]{64}$',_utf8mb4'c') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Material.ResourceHash')) =
                _utf8mb4'STRING') and (char_length(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material.ResourceHash'))) = 64) and
                regexp_like(json_unquote(json_extract(convert(`receipt_input_json` using
                utf8mb4),_utf8mb4'$.Offer.Material.ResourceHash')),_utf8mb4'^[0-9a-fA-F]{64}$',_utf8mb4'c') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request')) = _utf8mb4'OBJECT') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop')) = _utf8mb4'OBJECT') and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Template')) = _utf8mb4'INTEGER')
                and (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Template') = `product_id`) and
                (json_type(json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Count')) = _utf8mb4'INTEGER')
                and (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Count') = 1) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Npc') =
                json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Npc')) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Request.Shop') =
                json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Shop')) and
                (((json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Npc') = 400001285) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Shop') = 400000197) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Town') = 38) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Area') = 1)) or
                ((json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Npc') = 400001286) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Shop') = 400000199) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Town') = 135) and
                (json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Shop.Area') = 0)))),0) = 1)),
              CONSTRAINT `ck_fate_result` CHECK ((coalesce(((json_extract(convert(`receipt_result_json` using
                utf8mb4),_utf8mb4'$.Template') = json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Product'))
                and (json_extract(convert(`receipt_result_json` using utf8mb4),_utf8mb4'$.Material') =
                json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Material')) and
                (json_type(json_extract(convert(`receipt_result_json` using utf8mb4),_utf8mb4'$.Count')) = _utf8mb4'INTEGER') and
                (json_extract(convert(`receipt_result_json` using utf8mb4),_utf8mb4'$.Count') = 1) and
                (json_type(json_extract(convert(`receipt_result_json` using utf8mb4),_utf8mb4'$.Cost')) = _utf8mb4'INTEGER') and
                (json_extract(convert(`receipt_result_json` using utf8mb4),_utf8mb4'$.Cost') =
                json_extract(convert(`receipt_input_json` using utf8mb4),_utf8mb4'$.Offer.Cost'))),0) = 1)),
              CONSTRAINT `local_fate_exchange_purchases_chk_1` CHECK ((`event_id` = 4171)),
              CONSTRAINT `local_fate_exchange_purchases_chk_10` CHECK (((char_length(convert(`receipt_result_json` using
                utf8mb4)) between 1 and 65536) and (json_type(convert(`receipt_result_json` using utf8mb4)) =
                _utf8mb4'OBJECT'))),
              CONSTRAINT `local_fate_exchange_purchases_chk_11` CHECK (((char_length(convert(`receipt_grants_json` using
                utf8mb4)) between 1 and 65536) and (json_type(convert(`receipt_grants_json` using utf8mb4)) = _utf8mb4'ARRAY')
                and (json_length(convert(`receipt_grants_json` using utf8mb4)) = 1))),
              CONSTRAINT `local_fate_exchange_purchases_chk_12` CHECK ((((`product_id` in
                (490023504,490023509,490023514,490023515)) and (`period` = 0)) or ((`product_id` = 490023506) and (`period` =
                1)) or ((`product_id` in (490023507,490023510)) and (`period` = 2)))),
              CONSTRAINT `local_fate_exchange_purchases_chk_13` CHECK ((((`period` = 0) and (`period_key` = _utf8mb4'')) or
                ((`period` in (1,2)) and (`period_key` between _utf8mb4'00010101' and _utf8mb4'99991231') and
                regexp_like(convert(`period_key` using ascii),_utf8mb4'^[0-9]{8}$',_utf8mb4'c')))),
              CONSTRAINT `local_fate_exchange_purchases_chk_14` CHECK ((`receipt_key` =
                concat(_utf8mb4'fate-exchange:4171:',`product_id`,_utf8mb4':',`period`,_utf8mb4':',`period_key`))),
              CONSTRAINT `local_fate_exchange_purchases_chk_2` CHECK ((`purchased` = 1)),
              CONSTRAINT `local_fate_exchange_purchases_chk_3` CHECK ((`buyer_character_id` between 1 and 65535)),
              CONSTRAINT `local_fate_exchange_purchases_chk_4` CHECK ((`account_revision` > 0)),
              CONSTRAINT `local_fate_exchange_purchases_chk_5` CHECK ((`character_revision` > 0)),
              CONSTRAINT `local_fate_exchange_purchases_chk_6` CHECK (json_valid(convert(`receipt_input_json` using utf8mb4))),
              CONSTRAINT `local_fate_exchange_purchases_chk_7` CHECK (json_valid(convert(`receipt_result_json` using utf8mb4))),
              CONSTRAINT `local_fate_exchange_purchases_chk_8` CHECK (json_valid(convert(`receipt_grants_json` using utf8mb4))),
              CONSTRAINT `local_fate_exchange_purchases_chk_9` CHECK (((char_length(convert(`receipt_input_json` using utf8mb4))
                between 1 and 65536) and (json_type(convert(`receipt_input_json` using utf8mb4)) = _utf8mb4'OBJECT')))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_name_reservations", """
            CREATE TABLE `local_name_reservations` (
              `name_key` varbinary(120) NOT NULL,
              `character_id` bigint NOT NULL,
              `expires_at` bigint NOT NULL,
              PRIMARY KEY (`name_key`),
              CONSTRAINT `local_name_reservations_chk_1` CHECK ((`expires_at` > 0))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_shared_material_assets", """
            CREATE TABLE `local_shared_material_assets` (
              `account` varbinary(16) NOT NULL DEFAULT 'local',
              `instance_id` varbinary(32) NOT NULL,
              `template_json` longblob NOT NULL,
              `count` bigint NOT NULL,
              `slot` bigint NOT NULL,
              `attributes_json` longblob NOT NULL,
              `raw119` varbinary(119) NOT NULL,
              `detail` mediumblob NOT NULL,
              PRIMARY KEY (`account`,`slot`),
              UNIQUE KEY `next_shared_material_uid` (`instance_id`),
              CONSTRAINT `fk_shared_material_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `local_shared_material_assets_chk_1` CHECK (regexp_like(convert(`instance_id` using
                ascii),_utf8mb4'^[0-9A-Fa-f]{32}$',_utf8mb4'c')),
              CONSTRAINT `local_shared_material_assets_chk_2` CHECK ((`instance_id` <>
                _utf8mb4'00000000000000000000000000000000')),
              CONSTRAINT `local_shared_material_assets_chk_3` CHECK (json_valid(convert(`template_json` using utf8mb4))),
              CONSTRAINT `local_shared_material_assets_chk_4` CHECK ((`count` between 1 and 4294967295)),
              CONSTRAINT `local_shared_material_assets_chk_5` CHECK ((`slot` between 363 and 374)),
              CONSTRAINT `local_shared_material_assets_chk_6` CHECK (json_valid(convert(`attributes_json` using utf8mb4))),
              CONSTRAINT `local_shared_material_assets_chk_7` CHECK ((length(`raw119`) = 119)),
              CONSTRAINT `local_shared_material_assets_chk_8` CHECK ((length(`detail`) <= 65536)),
              CONSTRAINT `local_shared_material_assets_chk_9` CHECK ((coalesce(json_extract(convert(`template_json` using
                utf8mb4),_utf8mb4'$.TemplateId'),0) = (case `slot` when 363 then 3033 when 364 then 3034 when 365 then 3035 when
                366 then 3036 when 367 then 3037 when 368 then 3262 when 369 then 10100115 when 370 then 10100116 when 371 then
                10099773 when 372 then 10099774 when 373 then 10099775 when 374 then 10158124 end)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_weapon_assets", """
            CREATE TABLE `local_weapon_assets` (
              `account` varbinary(16) NOT NULL DEFAULT 'local',
              `character_id` bigint DEFAULT NULL,
              `instance_id` varbinary(32) NOT NULL,
              `template_id` bigint NOT NULL,
              `quality_seed` bigint NOT NULL,
              `durability` bigint NOT NULL,
              `maximum_durability` bigint NOT NULL,
              `minimum_level` bigint NOT NULL,
              `usable_jobs` bigint NOT NULL,
              `resource_hash` varbinary(64) NOT NULL,
              `location` bigint NOT NULL,
              `slot` bigint NOT NULL,
              `raw119` varbinary(119) NOT NULL,
              `attributes_json` longblob NOT NULL DEFAULT (0x6e756c6c),
              `detail` mediumblob NOT NULL DEFAULT (X''),
              `weapon_qualification_json` longblob NOT NULL DEFAULT (0x6e756c6c),
              `account_slot` bigint GENERATED ALWAYS AS ((case when (`location` = 12) then `slot` else NULL end)) VIRTUAL,
              PRIMARY KEY (`instance_id`),
              UNIQUE KEY `next_weapon_character_slot` (`character_id`,`location`,`slot`),
              UNIQUE KEY `next_weapon_account_slot` (`account`,`location`,`account_slot`),
              CONSTRAINT `fk_weapon_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `fk_weapon_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_weapon_assets_chk_1` CHECK (regexp_like(convert(`instance_id` using
                ascii),_utf8mb4'^[0-9A-Fa-f]{32}$',_utf8mb4'c')),
              CONSTRAINT `local_weapon_assets_chk_10` CHECK ((length(`raw119`) = 119)),
              CONSTRAINT `local_weapon_assets_chk_11` CHECK (json_valid(convert(`attributes_json` using utf8mb4))),
              CONSTRAINT `local_weapon_assets_chk_12` CHECK ((length(`detail`) <= 65536)),
              CONSTRAINT `local_weapon_assets_chk_13` CHECK (json_valid(convert(`weapon_qualification_json` using utf8mb4))),
              CONSTRAINT `local_weapon_assets_chk_14` CHECK ((((`location` = 12) and (`character_id` is null)) or ((`location`
                not in (12,255)) and (`character_id` is not null)) or (`location` = 255))),
              CONSTRAINT `local_weapon_assets_chk_15` CHECK (((`durability` >= 0) and (`durability` <= `maximum_durability`))),
              CONSTRAINT `local_weapon_assets_chk_16` CHECK ((((`location` = 0) and (`slot` between 3 and 64)) or ((`location` =
                3) and (`slot` in (12,24))) or ((`location` = 2) and (`slot` between 0 and 263)) or ((`location` = 12) and
                (`slot` between 0 and 255)) or ((`location` = 255) and (`slot` between 0 and 65535)))),
              CONSTRAINT `local_weapon_assets_chk_2` CHECK ((`instance_id` <> _utf8mb4'00000000000000000000000000000000')),
              CONSTRAINT `local_weapon_assets_chk_3` CHECK ((`template_id` between 1 and 4294967294)),
              CONSTRAINT `local_weapon_assets_chk_4` CHECK ((`quality_seed` between 1 and 999999998)),
              CONSTRAINT `local_weapon_assets_chk_5` CHECK ((`maximum_durability` between 0 and 65535)),
              CONSTRAINT `local_weapon_assets_chk_6` CHECK ((`minimum_level` between 1 and 255)),
              CONSTRAINT `local_weapon_assets_chk_7` CHECK ((`usable_jobs` between 1 and 65535)),
              CONSTRAINT `local_weapon_assets_chk_8` CHECK (regexp_like(convert(`resource_hash` using
                ascii),_utf8mb4'^[0-9A-Fa-f]{64}$',_utf8mb4'c')),
              CONSTRAINT `local_weapon_assets_chk_9` CHECK ((`location` in (0,2,3,12,255)))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """),
        new("local_item_assets", """
            CREATE TABLE `local_item_assets` (
              `account` varbinary(16) NOT NULL DEFAULT 'local',
              `character_id` bigint DEFAULT NULL,
              `instance_id` varbinary(32) NOT NULL,
              `template_json` longblob NOT NULL,
              `count` bigint NOT NULL,
              `location` bigint NOT NULL,
              `slot` bigint NOT NULL,
              `attributes_json` longblob NOT NULL,
              `raw119` varbinary(119) NOT NULL,
              `detail` mediumblob NOT NULL,
              `account_slot` bigint GENERATED ALWAYS AS ((case when (`location` in (12,44,45)) then `slot` else NULL end))
                VIRTUAL,
              PRIMARY KEY (`instance_id`),
              UNIQUE KEY `next_item_character_slot` (`character_id`,`location`,`slot`),
              UNIQUE KEY `next_item_account_slot` (`account`,`location`,`account_slot`),
              CONSTRAINT `fk_item_account` FOREIGN KEY (`account`) REFERENCES `local_entry_accounts` (`account`),
              CONSTRAINT `fk_item_character` FOREIGN KEY (`character_id`) REFERENCES `local_entry_characters` (`id`),
              CONSTRAINT `local_item_assets_chk_1` CHECK (regexp_like(convert(`instance_id` using
                ascii),_utf8mb4'^[0-9A-Fa-f]{32}$',_utf8mb4'c')),
              CONSTRAINT `local_item_assets_chk_10` CHECK ((((`location` in (12,44,45)) and (`character_id` is null)) or
                ((`location` not in (12,44,45,255)) and (`character_id` is not null)) or (`location` = 255))),
              CONSTRAINT `local_item_assets_chk_11` CHECK (((`location` <> 44) or ((`slot` between 0 and 23) and (`count` = 1)
                and (0 <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.FateCollection') =
                cast(_utf8mb4'true' as json)) or (json_extract(convert(`template_json` using
                utf8mb4),_utf8mb4'$.FateCollection') = 1)),false)) and (0 <> coalesce((json_extract(convert(`template_json`
                using utf8mb4),_utf8mb4'$.Kind') = 2),false))))),
              CONSTRAINT `local_item_assets_chk_12` CHECK (((coalesce(json_type(json_extract(convert(`template_json` using
                utf8mb4),_utf8mb4'$.AccountCommonInventory')),_utf8mb4'NULL') = _utf8mb4'NULL') or
                (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.AccountCommonInventory') = cast(_utf8mb4'false'
                as json)) or (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.AccountCommonInventory') = 0) or (0
                <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.AccountCommonInventory') =
                cast(_utf8mb4'true' as json)) and ((coalesce(json_type(json_extract(convert(`template_json` using
                utf8mb4),_utf8mb4'$.FateCollection')),_utf8mb4'NULL') = _utf8mb4'NULL') or (json_extract(convert(`template_json`
                using utf8mb4),_utf8mb4'$.FateCollection') = cast(_utf8mb4'false' as json)) or
                (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.FateCollection') = 0)) and
                (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 2) and
                (json_type(json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit')) = _utf8mb4'INTEGER') and
                (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit') between 1 and 4294967295) and
                (`location` in (45,255)) and (`count` between 1 and 2147483647) and (`count` <=
                json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.StackLimit'))),false)))),
              CONSTRAINT `local_item_assets_chk_13` CHECK (((`location` <> 45) or ((`slot` between 0 and 49) and (0 <>
                coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.AccountCommonInventory') =
                cast(_utf8mb4'true' as json)) or (json_extract(convert(`template_json` using
                utf8mb4),_utf8mb4'$.AccountCommonInventory') = 1)),false))))),
              CONSTRAINT `local_item_assets_chk_14` CHECK (((`location` <> 7) or ((`slot` between 216 and 271) and (0 <>
                coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.PetConsumable') = cast(_utf8mb4'true'
                as json)) and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 2)),false))))),
              CONSTRAINT `local_item_assets_chk_15` CHECK (((`location` <> 38) or ((`slot` between 0 and 55) and (`count` = 1)
                and (0 <> coalesce(((json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.Kind') = 1) and
                (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.WornSlotIsNative') = cast(_utf8mb4'true' as
                json)) and (json_extract(convert(`template_json` using utf8mb4),_utf8mb4'$.WornSlot') = 32)),false))))),
              CONSTRAINT `local_item_assets_chk_2` CHECK ((`instance_id` <> _utf8mb4'00000000000000000000000000000000')),
              CONSTRAINT `local_item_assets_chk_3` CHECK (json_valid(convert(`template_json` using utf8mb4))),
              CONSTRAINT `local_item_assets_chk_4` CHECK ((`count` between 1 and 4294967295)),
              CONSTRAINT `local_item_assets_chk_5` CHECK ((`location` in (0,2,3,7,12,38,44,45,255))),
              CONSTRAINT `local_item_assets_chk_6` CHECK ((`slot` between 0 and 65535)),
              CONSTRAINT `local_item_assets_chk_7` CHECK (json_valid(convert(`attributes_json` using utf8mb4))),
              CONSTRAINT `local_item_assets_chk_8` CHECK ((length(`raw119`) = 119)),
              CONSTRAINT `local_item_assets_chk_9` CHECK ((length(`detail`) <= 65536))
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
            """)
    ]);

    internal static IReadOnlyList<MySqlTableDefinition> LocalEntryV1 => LocalEntry;

    internal const int AccountSchemaVersion = 3;
    internal const string CloudAccountCheck = "CHECK (((`account` = _utf8mb4'local') or (regexp_like(convert(`account` using ascii),_utf8mb4'^cloud:[1-9][0-9]{0,9}$',_utf8mb4'c') and (cast(substr(`account`,7) as unsigned) <= 4294967295))))";

    internal static readonly IReadOnlyList<MySqlTableDefinition> CloudAccountsV2 = Array.AsReadOnly(
        LocalEntry.Select(table => table.Name switch
        {
            "local_entry_accounts" => table with
            {
                CreateSql = table.CreateSql
                    .Replace("PRIMARY KEY (`account`),", "PRIMARY KEY (`account`),\n  UNIQUE KEY `next_account_owner` (`owner`),", StringComparison.Ordinal)
                    .Replace("CHECK ((`account` = _utf8mb4'local'))", CloudAccountCheck, StringComparison.Ordinal)
            },
            "local_entry_characters" => table with
            {
                CreateSql = table.CreateSql.Replace("UNIQUE KEY `next_character_account_name` (`account`,`name_key`)",
                    "UNIQUE KEY `next_character_global_name` (`name_key`)", StringComparison.Ordinal)
                    .Replace("_utf8mb4'^[0-9A-Fa-f]{64}$'", "_ascii'^[0-9A-Fa-f]{64}$'", StringComparison.Ordinal)
            },
            _ => table
        }).ToArray());
    private static readonly IReadOnlyList<MySqlTableDefinition> CloudLocalEntry = Array.AsReadOnly(
        CloudAccountsV2.Select(table=>table.Name!="local_entry_accounts"?table:table with
        {
            CreateSql=table.CreateSql.Replace("`cera` bigint NOT NULL DEFAULT '0',",
                "`cera` bigint NOT NULL DEFAULT '0',\n  `mileage` int NOT NULL DEFAULT '0',\n  `mileage_by_cashshop` int NOT NULL DEFAULT '0',\n  `today_mileage` int NOT NULL DEFAULT '0',\n  `summer2021_mask` int NOT NULL DEFAULT '0',\n  `summer2021_chance` tinyint unsigned NOT NULL DEFAULT '0',\n  `summer2021_claimed` tinyint NOT NULL DEFAULT '0',\n  `backgrounds_json` longblob NOT NULL DEFAULT (0x5b5d),\n  `background_group` tinyint unsigned NOT NULL DEFAULT '0',\n  `background_id` smallint unsigned NOT NULL DEFAULT '0',",StringComparison.Ordinal)
                .Replace("CONSTRAINT `local_entry_accounts_chk_2`",
                    "CONSTRAINT `local_entry_accounts_chk_13` CHECK ((`mileage` >= 0)),\n  CONSTRAINT `local_entry_accounts_chk_14` CHECK ((`mileage_by_cashshop` >= 0)),\n  CONSTRAINT `local_entry_accounts_chk_15` CHECK ((`today_mileage` >= 0)),\n  CONSTRAINT `local_entry_accounts_chk_16` CHECK ((`summer2021_mask` between 0 and 131070)),\n  CONSTRAINT `local_entry_accounts_chk_17` CHECK ((`summer2021_chance` between 0 and 4)),\n  CONSTRAINT `local_entry_accounts_chk_18` CHECK ((`summer2021_claimed` between 0 and 1)),\n  CONSTRAINT `local_entry_accounts_chk_19` CHECK (json_valid(convert(`backgrounds_json` using utf8mb4))),\n  CONSTRAINT `local_entry_accounts_chk_2`",StringComparison.Ordinal)
                .Replace("CONSTRAINT `local_entry_accounts_chk_3`", "CONSTRAINT `local_entry_accounts_chk_20` CHECK ((`background_group` between 0 and 1)),\n  CONSTRAINT `local_entry_accounts_chk_21` CHECK ((`background_id` between 0 and 32767)),\n  CONSTRAINT `local_entry_accounts_chk_22` CHECK ((length(`backgrounds_json`) <= 4096)),\n  CONSTRAINT `local_entry_accounts_chk_3`",StringComparison.Ordinal)
        }).ToArray());
}
