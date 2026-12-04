-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- MITRE ATT&CK catalogue, spec docs/features/attack-catalogue.md (S62 §4), T466.
-- EF migration 20261204140215_AttackCatalogue.

-- exploitation_signal_syncs: the SHA-256 of the file an ATT&CK run read (S62 §4.2) and the attack-patterns the reader
-- dropped (S62 §6, counted, never silent). Existing KEV and EPSS runs keep NULL and 0.
ALTER TABLE `exploitation_signal_syncs` ADD COLUMN IF NOT EXISTS `content_sha256` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL;
ALTER TABLE `exploitation_signal_syncs` ADD COLUMN IF NOT EXISTS `discarded_count` int(11) NOT NULL DEFAULT 0;

-- attack_techniques: the synchronized Enterprise catalogue (S62 §4.1). Public and global, not entity-scoped. Rows are
-- never deleted (D3), and no foreign key ties risk_attack_techniques or vulnerability_attack_techniques to it (D4): a
-- link survives a catalogue that is absent, older, or no longer carries the id.
CREATE TABLE IF NOT EXISTS `attack_techniques` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `domain` int(11) NOT NULL,
    `technique_id` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `parent_technique_id` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `name` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `tactics` varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `is_subtechnique` tinyint(1) NOT NULL,
    `revoked` tinyint(1) NOT NULL,
    `deprecated` tinyint(1) NOT NULL,
    `revoked_by_technique_id` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `stix_id` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `stix_modified_at` datetime NOT NULL,
    `attack_version` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `missing_since` datetime NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`)
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE UNIQUE INDEX IF NOT EXISTS `uq_attack_techniques_domain_technique_id` ON `attack_techniques` (`domain`, `technique_id`);

CREATE INDEX IF NOT EXISTS `idx_attack_techniques_name` ON `attack_techniques` (`name`);
