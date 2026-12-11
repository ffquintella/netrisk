-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T500 (S67) -- one mitigation per risk. EF migration 20261211120000_MitigationsUniqueRiskId.
--
-- Existing duplicates are never resolved here (Structure/102.sql precedent). Which plan a risk keeps (its tasks,
-- teams, controls, files and economics hang off it) is a decision for a person, so when any risk has more than one
-- mitigation the version stops before changing anything, with the count in the error, and db_version stays at 127.
-- The operator step is in docs/product-guides/installation.md (db_version 128); then `database update` runs again.
SET @nr_ddl = (SELECT IF(COUNT(*) = 0, 'DO 0',
        CONCAT('SIGNAL SQLSTATE ''45000'' SET MESSAGE_TEXT = ''Cannot add uq_mitigations_risk_id: ', COUNT(*),
               ' risk(s) have more than one mitigation. Nothing was changed. Keep one mitigation per risk ',
               '(docs/product-guides/installation.md, db_version 128), then run the upgrade again.'''))
    FROM (SELECT `risk_id` FROM `mitigations` GROUP BY `risk_id` HAVING COUNT(*) > 1) AS `duplicated`);
PREPARE nr_ddl FROM @nr_ddl;
EXECUTE nr_ddl;
DEALLOCATE PREPARE nr_ddl;

-- The fk_risks constraint needs an index on risk_id, so the unique one goes in before the legacy one goes.
CREATE UNIQUE INDEX IF NOT EXISTS `uq_mitigations_risk_id` ON `mitigations` (`risk_id`);

ALTER TABLE `mitigations` DROP INDEX IF EXISTS `fk_risks`;
