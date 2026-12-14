-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement converges when applied again.

-- T505 -- nr_files.risk_id loses its legacy DEFAULT 0. EF migration 20261214114659_NrFilesRiskIdNoDefault.
--
-- The base schema (Structure/1.sql) declared `risk_id int(11) NULL DEFAULT 0`, and the EF model mirrored the default,
-- so EF left a null risk out of the INSERT and the database stored 0: every attachment without a risk (incident,
-- response-plan, assessment-evidence and process-document files) read as attached to a risk 0 that does not exist,
-- and the file access check asked for riskmanagement instead of its real parent's permission.
--
-- MODIFY restates the whole column, so a second run is a no-op. idx_risk_id is kept; there is no foreign key on the
-- column. The zeros already stored are turned into NULL by Data/130.sql (DML belongs there).

ALTER TABLE `nr_files` MODIFY COLUMN `risk_id` int(11) NULL DEFAULT NULL;
