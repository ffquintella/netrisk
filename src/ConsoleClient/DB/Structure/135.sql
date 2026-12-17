-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T574 (S72) -- the assessment run a finding came from, a structured origin instead of the free-text
-- ImportSource 'assessment' alone. EF migration 20261217120000_VulnerabilityAssessmentOrigin.
--
-- ON DELETE SET NULL: deleting the run keeps the finding; only the origin goes.
ALTER TABLE `vulnerabilities` ADD COLUMN IF NOT EXISTS `assessment_run_id` int(11) NULL;

CREATE INDEX IF NOT EXISTS `idx_vulnerabilities_assessment_run_id` ON `vulnerabilities` (`assessment_run_id`);

ALTER TABLE `vulnerabilities` ADD CONSTRAINT `fk_vulnerabilities_assessment_run_id` FOREIGN KEY IF NOT EXISTS (`assessment_run_id`) REFERENCES `assessment_runs` (`Id`) ON DELETE SET NULL;
