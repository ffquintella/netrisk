START TRANSACTION;

-- MITRE ATT&CK catalogue, S62 §4 (T466) -- no rows are written: the catalogue is filled by the weekly sync or by
-- `netrisk-console attack-catalogue import`, and until one of them applies a bundle the server keeps the shape-only rule
-- for technique ids (S62 §8). Existing exploitation_signal_syncs rows keep content_sha256 NULL and discarded_count 0.
-- Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below
-- would stop being the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261204140215_AttackCatalogue', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '124' where name = 'db_version';

COMMIT;
