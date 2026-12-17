START TRANSACTION;

-- T574 (S72) -- Structure/135.sql added vulnerabilities.assessment_run_id. Pure DML: a CREATE or ALTER here would
-- commit the transaction out from under the rest, and the db_version bump below would stop being the commit point.

-- T574 backfill: a finding the run viewer raised before the column existed names its run only in its description,
-- which the viewer has written as 'Created by assessment run: <id> - <assessment>' since assessments raised findings.
-- Only those rows are filled: importer 'assessment', that exact prefix with a numeric id, no origin yet, and a run
-- with that id still present. Anything else -- an edited description, a deleted run -- stays null.
UPDATE `vulnerabilities` v
    JOIN `assessment_runs` r
      ON r.`Id` = CAST(SUBSTRING_INDEX(SUBSTRING(v.`Description`, 28), ' - ', 1) AS UNSIGNED)
SET v.`assessment_run_id` = r.`Id`
WHERE v.`ImportSource` = 'assessment'
  AND v.`assessment_run_id` IS NULL
  AND v.`Description` REGEXP '^Created by assessment run: [0-9]+ - ';

-- Entity backfill: the viewer raised these findings with no entity_id, so the entity-scope filter hid them from every
-- reader without global scope. They take the entity of the run they name; a finding that already has one is left alone.
UPDATE `vulnerabilities` v
    JOIN `assessment_runs` r ON r.`Id` = v.`assessment_run_id`
SET v.`EntityId` = r.`EntityId`
WHERE v.`ImportSource` = 'assessment'
  AND v.`EntityId` IS NULL;

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261217120000_VulnerabilityAssessmentOrigin', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '135' where name = 'db_version';

COMMIT;
