START TRANSACTION;

-- S71 (M85, T533-T535) -- Structure/133.sql added the answer type of a question, its number range and entity
-- filter, and the entity an answer names. Pure DML: a CREATE or ALTER here would commit the transaction out from
-- under the rest, and the db_version bump below would stop being the commit point.
--
-- Nothing is back-filled: the column's DEFAULT 0 already makes every existing question multiple choice.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261216120000_AssessmentAnswerTypes', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '133' where name = 'db_version';

COMMIT;
