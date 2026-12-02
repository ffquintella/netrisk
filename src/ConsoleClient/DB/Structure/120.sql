-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- Connector spec S6 section 2, T7 -- the generic connector connection store: one row per connection of any
-- plugin-supplied connector kind, and one row per secret field of a connection.
-- EF migration 20261202193211_IntegrationConnectionStore. tenable_connections is not altered (T25 drops it after the cut-over).

CREATE TABLE IF NOT EXISTS `integration_connections` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `kind` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `plugin_name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `entity_id` int(11) NULL,
    `enabled` tinyint(1) NOT NULL,
    `sync_interval_hours` int(11) NOT NULL,
    `settings` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `cursors` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `config_version` int(11) NOT NULL,
    `adopted_from_id` int(11) NULL,
    `next_due_at` datetime NULL,
    `last_sync_at` datetime NULL,
    `last_sync_status` int(11) NULL,
    `last_sync_error` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_integration_connections_entity_id` FOREIGN KEY (`entity_id`) REFERENCES `entities` (`Id`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

-- A cleared secret deletes its row; the rows go with their connection.
CREATE TABLE IF NOT EXISTS `integration_connection_secrets` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `connection_id` int(11) NOT NULL,
    `field_key` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `encrypted_value` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_integration_connection_secrets_connection_id` FOREIGN KEY (`connection_id`) REFERENCES `integration_connections` (`id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_integration_connections_entity_id` ON `integration_connections` (`entity_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_integration_connections_kind_name` ON `integration_connections` (`kind`, `name`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_integration_connections_adopted_from_id` ON `integration_connections` (`adopted_from_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_integration_connection_secrets_connection_field` ON `integration_connection_secrets` (`connection_id`, `field_key`);

-- D16 (S6 section 5): the counter starts clear of every id the built-in connector ever issued, deleted ones included,
-- with 1000 to spare: the larger of its highest id + 1 and its own counter, plus 1000. Set only while the table is
-- empty, and never below the table's own counter, so a retry cannot move a counter that has issued an id.
-- This block stays last in the file and its comments carry no quotes (the table-reference test unwraps guards raw).
SET @nr_counter = GREATEST(
    GREATEST(COALESCE((SELECT MAX(`id`) FROM `tenable_connections`), 0) + 1,
             COALESCE((SELECT `AUTO_INCREMENT` FROM information_schema.TABLES
                        WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = 'tenable_connections'), 1)) + 1000,
    COALESCE((SELECT `AUTO_INCREMENT` FROM information_schema.TABLES
               WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = 'integration_connections'), 1));
SET @nr_ddl = IF((SELECT COUNT(*) FROM `integration_connections`) = 0,
                 CONCAT('ALTER TABLE `integration_connections` AUTO_INCREMENT = ', @nr_counter),
                 'DO 0');
PREPARE nr_ddl FROM @nr_ddl; EXECUTE nr_ddl; DEALLOCATE PREPARE nr_ddl;
