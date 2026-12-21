START TRANSACTION;

-- T460 (S61 §7.1.1, M71) -- Structure/138.sql created dashboard_default_layouts. Pure DML: a CREATE or ALTER here
-- would commit the transaction out from under the rest, and the db_version bump below would stop being the commit
-- point. No row is seeded: until an administrator sets one, users without a layout of their own see the factory
-- default, which lives in the client.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261218200000_DashboardDefaultLayouts', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '138' where name = 'db_version';

COMMIT;
