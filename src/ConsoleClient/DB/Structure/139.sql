-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T581 (S77 D7, M90) -- delegated API tokens. EF migration 20261222105732_ApiTokenDelegation.

-- inherits_user_permissions DEFAULT 1: every token that exists becomes a legacy token and keeps its owner's
-- permissions; the service writes the value for every new token. is_entity_bound makes a token whose bound entity
-- is deleted stop working (fk_api_tokens_entity_id stays ON DELETE SET NULL; Data/139.sql marks the bound rows).
-- revocation_reason is the C# enum ApiTokenRevocationReason. last_used_ip is varchar, never char(n).
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `inherits_user_permissions` tinyint(1) NOT NULL DEFAULT 1;
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `is_entity_bound` tinyint(1) NOT NULL DEFAULT 0;
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `last_used_ip` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL;
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `replaces_token_id` int(11) NULL;
ALTER TABLE `api_tokens` ADD COLUMN IF NOT EXISTS `revocation_reason` int(11) NULL;

-- Unique: a token has at most one successor, so of two rotations racing on one token the second insert fails and is
-- answered 409 (T590 review). Every existing row is NULL here, which a unique index admits any number of times.
CREATE UNIQUE INDEX IF NOT EXISTS `uq_api_tokens_replaces_token_id` ON `api_tokens` (`replaces_token_id`);

-- A rotation's link to the token it replaced; deleting the old row only forgets the link.
ALTER TABLE `api_tokens`
    ADD CONSTRAINT `fk_api_tokens_replaces_token_id` FOREIGN KEY IF NOT EXISTS (`replaces_token_id`)
        REFERENCES `api_tokens` (`id`) ON DELETE SET NULL;

-- The permission keys a delegated token may use. CASCADE on both sides: deleting the token takes its rows, and
-- deleting a permission narrows every token that was delegated it, never widens one.
CREATE TABLE IF NOT EXISTS `api_token_permissions` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `api_token_id` int(11) NOT NULL,
    `permission_id` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_api_token_permissions_api_token_id` FOREIGN KEY (`api_token_id`) REFERENCES `api_tokens` (`id`) ON DELETE CASCADE,
    CONSTRAINT `fk_api_token_permissions_permission_id` FOREIGN KEY (`permission_id`) REFERENCES `permissions` (`id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_api_token_permissions_permission_id` ON `api_token_permissions` (`permission_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_api_token_permissions_api_token_id_permission_id` ON `api_token_permissions` (`api_token_id`, `permission_id`);
