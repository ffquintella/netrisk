START TRANSACTION;

-- Connector spec S6 section 2, T7 -- the generic connector connection store. No rows are copied here: adopting the
-- built-in Tenable connections is a separate, audited operation (S6 section 8).
-- Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below
-- would stop being the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261202193211_IntegrationConnectionStore', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '120' where name = 'db_version';

COMMIT;
