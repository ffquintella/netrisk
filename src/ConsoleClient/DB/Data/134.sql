START TRANSACTION;

-- S72 (M86, T544) -- Structure/134.sql created assessment_run_risks and assessment_run_answer_risks; no rows are written
-- to them. Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version
-- bump below would stop being the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261216143145_AssessmentRiskLinks', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '134' where name = 'db_version';

COMMIT;
