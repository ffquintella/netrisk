START TRANSACTION;

-- T581 (S77 D7, M90) -- Structure/139.sql added the delegation columns to api_tokens and api_token_permissions. Pure
-- DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below
-- would stop being the commit point.

-- A token issued bound to an entity is marked so, which is what makes it stop working if the entity is deleted
-- (S77 G5) instead of silently carrying its owner's whole scope. Re-runnable: it only touches unmarked rows.
UPDATE `api_tokens` SET `is_entity_bound` = 1 WHERE `entity_id` IS NOT NULL AND `is_entity_bound` = 0;

-- Self-service issuance (S77 D7). Granted to nobody: it is given through profiles like any other permission. No
-- explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is idempotent (Data/119.sql pattern).
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('api_tokens_own', 'Able to issue their own API tokens',
        'Lets the user issue, rotate and revoke API tokens that act as themselves, each carrying only the permissions they choose from their own. It grants nothing else; issuing tokens for other users still needs the configuration permission.', 1);

-- The token policy (S77 D7). `name` is the primary key, so INSERT IGNORE keeps a value an operator already set.
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_default_lifetime_days', '90');
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_max_lifetime_days', '180');
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_rotation_overlap_hours', '24');
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_default_rate_limit_per_minute', '120');
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_max_active_per_user', '10');
-- observe: a legacy token reaching an action that declares none of its scopes is allowed and logged; enforce refuses
-- it. Delegated tokens are always refused there (S77 D4).
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('api_tokens_scope_confinement', 'observe');

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222105732_ApiTokenDelegation', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '139' where name = 'db_version';

COMMIT;
