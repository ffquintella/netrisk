START TRANSACTION;

-- T452 (S61 §7.1, M71) -- Structure/137.sql created user_dashboard_layouts. Pure DML: a CREATE or ALTER here would
-- commit the transaction out from under the rest, and the db_version bump below would stop being the commit point.
-- No row is seeded: a user without a layout of their own sees the default one, which lives in the client.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261218163134_UserDashboardLayouts', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '137' where name = 'db_version';

COMMIT;
