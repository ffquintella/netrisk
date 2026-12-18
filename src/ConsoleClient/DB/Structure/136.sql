-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T603 (S79, M92) -- plugin manifest and install-time approval. EF migration
-- 20261218142253_PluginExtensionsApproval. Version 136 was reserved by T581 (S77), which is not built;
-- the numbered versions must stay contiguous, so this milestone takes 136 and S77 moves to the next one.

-- plugin_installations: one row per plugin package seen, with the manifest as reviewed and its state.
-- plugin_capability_grants: the current decision per capability per installation.

-- plugin_grant_events: append-only lifecycle trail of every approval change.
-- plugin_data_access_events: append-only, one row per reader or outbound call (written from M93 on).

CREATE TABLE IF NOT EXISTS `plugin_installations` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `plugin_key` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `plugin_name` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `plugin_version` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `publisher` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `manifest_schema` int(11) NOT NULL,
    `manifest_sha256` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `package_sha256` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `manifest_json` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `signature_thumbprint` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `signature_trusted` tinyint(1) NOT NULL,
    `unsigned_acknowledged` tinyint(1) NOT NULL,
    `install_directory` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `state` int(11) NOT NULL,
    `caller_salt` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `decided_by_id` int(11) NULL,
    `decided_at` datetime NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_plugin_installations_state` CHECK (`state` >= 1 AND `state` <= 8),
    CONSTRAINT `fk_plugin_installations_decided_by_id` FOREIGN KEY (`decided_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `plugin_capability_grants` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `plugin_installation_id` int(11) NOT NULL,
    `capability` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `requested_parameters` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `granted_parameters` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `required` tinyint(1) NOT NULL,
    `decision` int(11) NOT NULL,
    `carried_over_from_id` int(11) NULL,
    `decided_by_id` int(11) NULL,
    `decided_at` datetime NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_plugin_capability_grants_decision` CHECK (`decision` >= 1 AND `decision` <= 4),
    CONSTRAINT `fk_plugin_capability_grants_carried_over_from_id` FOREIGN KEY (`carried_over_from_id`) REFERENCES `plugin_capability_grants` (`id`) ON DELETE RESTRICT,
    CONSTRAINT `fk_plugin_capability_grants_decided_by_id` FOREIGN KEY (`decided_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_plugin_capability_grants_plugin_installation_id` FOREIGN KEY (`plugin_installation_id`) REFERENCES `plugin_installations` (`id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `plugin_data_access_events` (
    `id` bigint(20) NOT NULL AUTO_INCREMENT,
    `plugin_installation_id` int(11) NOT NULL,
    `user_id` int(11) NULL,
    `capability` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `operation` int(11) NOT NULL,
    `source_id` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `row_count` int(11) NOT NULL,
    `outcome` int(11) NOT NULL,
    `target_host` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `correlation_id` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_plugin_data_access_events_operation` CHECK (`operation` >= 1 AND `operation` <= 4),
    CONSTRAINT `ck_plugin_data_access_events_outcome` CHECK (`outcome` >= 1 AND `outcome` <= 6),
    CONSTRAINT `fk_plugin_data_access_events_plugin_installation_id` FOREIGN KEY (`plugin_installation_id`) REFERENCES `plugin_installations` (`id`) ON DELETE RESTRICT,
    CONSTRAINT `fk_plugin_data_access_events_user_id` FOREIGN KEY (`user_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `plugin_grant_events` (
    `id` bigint(20) NOT NULL AUTO_INCREMENT,
    `plugin_installation_id` int(11) NOT NULL,
    `plugin_key` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `event` int(11) NOT NULL,
    `capability` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `parameters` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `actor_id` int(11) NULL,
    `actor` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `correlation_id` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_plugin_grant_events_event` CHECK (`event` >= 1 AND `event` <= 14),
    CONSTRAINT `fk_plugin_grant_events_actor_id` FOREIGN KEY (`actor_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_plugin_grant_events_plugin_installation_id` FOREIGN KEY (`plugin_installation_id`) REFERENCES `plugin_installations` (`id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_plugin_capability_grants_carried_over_from_id` ON `plugin_capability_grants` (`carried_over_from_id`);

CREATE INDEX IF NOT EXISTS `idx_plugin_capability_grants_decided_by_id` ON `plugin_capability_grants` (`decided_by_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_plugin_capability_grants_plugin_installation_id_capability` ON `plugin_capability_grants` (`plugin_installation_id`, `capability`);

CREATE INDEX IF NOT EXISTS `idx_plugin_data_access_events_plugin_installation_id_created_at` ON `plugin_data_access_events` (`plugin_installation_id`, `created_at`);

CREATE INDEX IF NOT EXISTS `idx_plugin_data_access_events_user_id_created_at` ON `plugin_data_access_events` (`user_id`, `created_at`);

CREATE INDEX IF NOT EXISTS `idx_plugin_grant_events_actor_id` ON `plugin_grant_events` (`actor_id`);

CREATE INDEX IF NOT EXISTS `idx_plugin_grant_events_plugin_installation_id_created_at` ON `plugin_grant_events` (`plugin_installation_id`, `created_at`);

CREATE INDEX IF NOT EXISTS `idx_plugin_grant_events_plugin_key_created_at` ON `plugin_grant_events` (`plugin_key`, `created_at`);

CREATE INDEX IF NOT EXISTS `idx_plugin_installations_decided_by_id` ON `plugin_installations` (`decided_by_id`);

CREATE INDEX IF NOT EXISTS `idx_plugin_installations_plugin_key_state` ON `plugin_installations` (`plugin_key`, `state`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_plugin_installations_plugin_key_package_sha256` ON `plugin_installations` (`plugin_key`, `package_sha256`);

-- S79 D2.11: both event tables are append-only by database restriction, not only in the application
-- (PluginGrantRecorder): any UPDATE or DELETE is refused. Foreign-key actions do not fire triggers in
-- MariaDB, so deleting a user still detaches actor_id / user_id through ON DELETE SET NULL.

-- MySqlConnector sends compound statements directly, so client-only DELIMITER directives must not be used.
CREATE TRIGGER IF NOT EXISTS `trg_plugin_grant_events_no_update`
BEFORE UPDATE ON `plugin_grant_events`
FOR EACH ROW
BEGIN
    SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'plugin_grant_events is append-only';
END;

CREATE TRIGGER IF NOT EXISTS `trg_plugin_grant_events_no_delete`
BEFORE DELETE ON `plugin_grant_events`
FOR EACH ROW
BEGIN
    SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'plugin_grant_events is append-only';
END;

CREATE TRIGGER IF NOT EXISTS `trg_plugin_data_access_events_no_update`
BEFORE UPDATE ON `plugin_data_access_events`
FOR EACH ROW
BEGIN
    SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'plugin_data_access_events is append-only';
END;

CREATE TRIGGER IF NOT EXISTS `trg_plugin_data_access_events_no_delete`
BEFORE DELETE ON `plugin_data_access_events`
FOR EACH ROW
BEGIN
    SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'plugin_data_access_events is append-only';
END;
