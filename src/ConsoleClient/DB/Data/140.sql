START TRANSACTION;

-- T681 (S82 D1, M110) -- Structure/140.sql added entities.external_provider / external_id and their unique index. Pure
-- DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below would
-- stop being the commit point. No row is touched: every existing entity has no external identity.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261222180000_EntityExternalIdentity', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '140' where name = 'db_version';

COMMIT;
