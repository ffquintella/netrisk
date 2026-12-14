-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T504 -- documentation files of a business process. EF migration 20261214111137_EntityDocuments.
--
--   nr_files.documented_entity_id  int NULL, FK to entities(Id) ON DELETE CASCADE -- the
--                                  one-nullable-FK-per-attachment-target pattern of assessment_run_answer_id.
--                                  NULL on every existing row: no file documented an entity before this version.
--                                  Deleting the entity (or a subtree, through fk_parent) takes its documents with it.

ALTER TABLE `nr_files` ADD COLUMN IF NOT EXISTS `documented_entity_id` int(11) NULL;

CREATE INDEX IF NOT EXISTS `idx_nr_files_documented_entity_id` ON `nr_files` (`documented_entity_id`);

ALTER TABLE `nr_files` ADD CONSTRAINT `fk_nr_files_documented_entity_id` FOREIGN KEY IF NOT EXISTS (`documented_entity_id`) REFERENCES `entities` (`Id`) ON DELETE CASCADE;
