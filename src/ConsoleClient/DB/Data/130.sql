START TRANSACTION;

-- T505 -- Structure/130.sql dropped the DEFAULT 0 of nr_files.risk_id. No risk has id 0, so a stored 0 always meant
-- "no risk": it becomes NULL, and the file's real parent (incident, plan, answer, process, or none) decides who reads it.

UPDATE `nr_files` SET `risk_id` = NULL WHERE `risk_id` = 0;

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214114659_NrFilesRiskIdNoDefault', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '130' where name = 'db_version';

COMMIT;
