-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- S71 (M85, T533-T535) -- the kind of answer an assessment question takes. EF migration
-- 20261216120000_AssessmentAnswerTypes. The design is docs/features/assessment-answer-types.md.

-- answer_type: 0 is multiple choice, the only kind there was, so every existing question keeps behaving as it did.
ALTER TABLE `assessment_questions` ADD COLUMN IF NOT EXISTS `answer_type` int(11) NOT NULL DEFAULT 0;

-- The optional range of a number question.
ALTER TABLE `assessment_questions` ADD COLUMN IF NOT EXISTS `min_value` decimal(18,6) NULL;

ALTER TABLE `assessment_questions` ADD COLUMN IF NOT EXISTS `max_value` decimal(18,6) NULL;

-- Which entities an entity question offers, always applied inside the caller's entity scope.
ALTER TABLE `assessment_questions` ADD COLUMN IF NOT EXISTS `entity_filter_json` varchar(2000) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL;

-- The entity an entity answer names. ON DELETE SET NULL: deleting the entity keeps the answer, its comment, its
-- evidence and the label it was chosen under; only the link goes.
ALTER TABLE `assessment_run_answers` ADD COLUMN IF NOT EXISTS `entity_id` int(11) NULL;

CREATE INDEX IF NOT EXISTS `idx_assessment_run_answers_entity_id` ON `assessment_run_answers` (`entity_id`);

ALTER TABLE `assessment_run_answers` ADD CONSTRAINT `fk_assessment_run_answers_entity_id` FOREIGN KEY IF NOT EXISTS (`entity_id`) REFERENCES `entities` (`Id`) ON DELETE SET NULL;
