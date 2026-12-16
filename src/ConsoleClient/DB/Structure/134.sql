-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- S72 (M86, T544) -- the optional risk links of an assessment run and of each run answer, both many-to-many.
-- EF migration 20261216143145_AssessmentRiskLinks. The design is docs/features/assessment-risk-links.md.
--
-- The run, answer and risk FKs are ON DELETE CASCADE on the link row only: deleting one side removes the link, never
-- the other side. A deleted user leaves the link unattributed (SET NULL).

CREATE TABLE IF NOT EXISTS `assessment_run_risks` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `assessment_run_id` int(11) NOT NULL,
    `risk_id` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    `created_by_id` int(11) NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_assessment_run_risks_assessment_run_id` FOREIGN KEY (`assessment_run_id`) REFERENCES `assessment_runs` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `fk_assessment_run_risks_created_by_id` FOREIGN KEY (`created_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_assessment_run_risks_risk_id` FOREIGN KEY (`risk_id`) REFERENCES `risks` (`id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE UNIQUE INDEX IF NOT EXISTS `uq_assessment_run_risks_assessment_run_id_risk_id` ON `assessment_run_risks` (`assessment_run_id`, `risk_id`);

CREATE INDEX IF NOT EXISTS `idx_assessment_run_risks_risk_id` ON `assessment_run_risks` (`risk_id`);

CREATE INDEX IF NOT EXISTS `idx_assessment_run_risks_created_by_id` ON `assessment_run_risks` (`created_by_id`);

CREATE TABLE IF NOT EXISTS `assessment_run_answer_risks` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `assessment_run_answer_id` int(11) NOT NULL,
    `risk_id` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    `created_by_id` int(11) NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_assessment_run_answer_risks_assessment_run_answer_id` FOREIGN KEY (`assessment_run_answer_id`) REFERENCES `assessment_run_answers` (`id`) ON DELETE CASCADE,
    CONSTRAINT `fk_assessment_run_answer_risks_created_by_id` FOREIGN KEY (`created_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_assessment_run_answer_risks_risk_id` FOREIGN KEY (`risk_id`) REFERENCES `risks` (`id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE UNIQUE INDEX IF NOT EXISTS `uq_assessment_run_answer_risks_assessment_run_answer_id_risk_id` ON `assessment_run_answer_risks` (`assessment_run_answer_id`, `risk_id`);

CREATE INDEX IF NOT EXISTS `idx_assessment_run_answer_risks_risk_id` ON `assessment_run_answer_risks` (`risk_id`);

CREATE INDEX IF NOT EXISTS `idx_assessment_run_answer_risks_created_by_id` ON `assessment_run_answer_risks` (`created_by_id`);
