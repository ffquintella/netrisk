START TRANSACTION;

-- T603 (S79, M92) -- Structure/136.sql created the plugin approval tables and their append-only triggers. Pure DML:
-- a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below would
-- stop being the commit point. No row is seeded: a plugin without a manifest needs no approval and loads as before.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261218142253_PluginExtensionsApproval', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '136' where name = 'db_version';

COMMIT;
