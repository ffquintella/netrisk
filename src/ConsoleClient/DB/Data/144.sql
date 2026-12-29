START TRANSACTION;

-- T716 (S83, M112) -- Structure/144.sql created host_route_hops. Pure DML: a CREATE or ALTER here would commit the
-- transaction out from under the rest, and the db_version bump below would stop being the commit point.
-- No row is written: routes arrive with the next scan import.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261229205549_HostRouteHops', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '144' where name = 'db_version';

COMMIT;
