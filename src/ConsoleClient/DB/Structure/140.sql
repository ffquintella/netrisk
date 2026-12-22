-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T681 (S82 D1, M110) -- an entity's external identity. EF migration 20261222180000_EntityExternalIdentity.

-- Both NULL on every existing row; the systemic API sets them together or not at all. utf8mb4_bin: the unique index and
-- the lookups compare byte for byte, as the service does (the table's own collation is case-insensitive). varchar, never
-- char(n).
ALTER TABLE `entities` ADD COLUMN IF NOT EXISTS `external_provider` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL;
ALTER TABLE `entities` ADD COLUMN IF NOT EXISTS `external_id` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL;

-- One entity per pair. NULL pairs never collide, so every existing row satisfies it.
CREATE UNIQUE INDEX IF NOT EXISTS `uq_entities_external_provider_external_id` ON `entities` (`external_provider`, `external_id`);
