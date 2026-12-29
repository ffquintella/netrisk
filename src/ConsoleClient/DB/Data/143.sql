START TRANSACTION;

-- T710 (S83, M112) -- Structure/143.sql created network_locations and network_segments. Pure DML: a CREATE or ALTER here
-- would commit the transaction out from under the rest, and the db_version bump below would stop being the commit point.
-- No row is written: no location or subnet exists until a user declares one.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261229204440_NetworkTopology', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '143' where name = 'db_version';

COMMIT;
