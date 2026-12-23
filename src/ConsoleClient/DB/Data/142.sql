START TRANSACTION;

-- T596 (S77, S82 N8, M110) -- Structure/142.sql gave every API token an optional list of allowed client
-- networks. Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and
-- the db_version bump below would stop being the commit point. No existing token is touched, so none is
-- restricted by the upgrade.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222230000_ApiTokenAllowedNetworks', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '142' where name = 'db_version';

COMMIT;
