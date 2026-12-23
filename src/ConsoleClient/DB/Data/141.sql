START TRANSACTION;

-- T689 (S82 D6, M110) -- Structure/141.sql gave tags_taggees a key and tags a creation time. Pure DML: a CREATE or ALTER
-- here would commit the transaction out from under the rest, and the db_version bump below would stop being the commit
-- point. No existing row is touched.

-- How many tags the systemic API may create in any 24 hours, across every token (S82 D6), so a bad run cannot fill the
-- shared tags table. `name` is the primary key, so INSERT IGNORE keeps a value an operator already set.
INSERT IGNORE INTO `settings` (`name`, `value`) VALUES ('systemic_api_max_new_tags_per_day', '100');

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222200000_SystemicEntityTags', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '141' where name = 'db_version';

COMMIT;
