-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T710 (S83, M112) -- the locations and subnets a user declares for the network topology map. EF migration
-- 20261229204440_NetworkTopology.

CREATE TABLE IF NOT EXISTS `network_locations` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `name` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `description` varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `parent_id` int(11) NULL,
    `entity_id` int(11) NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_network_locations_entity_id` FOREIGN KEY (`entity_id`) REFERENCES `entities` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `fk_network_locations_parent_id` FOREIGN KEY (`parent_id`) REFERENCES `network_locations` (`id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `network_segments` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `name` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `cidr` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `location_id` int(11) NULL,
    `kind` int(11) NOT NULL,
    `parent_id` int(11) NULL,
    `entity_id` int(11) NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_network_segments_entity_id` FOREIGN KEY (`entity_id`) REFERENCES `entities` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `fk_network_segments_location_id` FOREIGN KEY (`location_id`) REFERENCES `network_locations` (`id`) ON DELETE SET NULL,
    CONSTRAINT `fk_network_segments_parent_id` FOREIGN KEY (`parent_id`) REFERENCES `network_segments` (`id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_network_locations_entity_id` ON `network_locations` (`entity_id`);

CREATE INDEX IF NOT EXISTS `idx_network_locations_parent_id` ON `network_locations` (`parent_id`);

CREATE INDEX IF NOT EXISTS `idx_network_segments_location_id` ON `network_segments` (`location_id`);

CREATE INDEX IF NOT EXISTS `idx_network_segments_parent_id` ON `network_segments` (`parent_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_network_segments_entity_id_cidr` ON `network_segments` (`entity_id`, `cidr`);
