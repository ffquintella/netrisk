START TRANSACTION;

-- T718 (S83, M112) -- Structure/145.sql created network_segment_links. Pure DML: a CREATE or ALTER here would commit the
-- transaction out from under the rest, and the db_version bump below would stop being the commit point.
-- No row is written: no link exists until a user draws one.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261229210326_NetworkSegmentLinks', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '145' where name = 'db_version';

COMMIT;
