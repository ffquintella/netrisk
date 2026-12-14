-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement converges when applied again.

-- S68 (T519) -- idx_audit_logs_entity_type_field. EF migration 20261214160000_AuditLogsEntityTypeFieldIndex.
--
-- Since 2.71.0 every entity property is in audit_logs, and the create/delete row of a property names its owning entity
-- in `field` (`entity:<id>`). An entity's history used to find those rows with a LIKE over the text of every property
-- dump in the table; it now seeks this index on (entity_type, field). Rows written before keep an empty field, so
-- they are one range of the same index.

CREATE INDEX IF NOT EXISTS `idx_audit_logs_entity_type_field` ON `audit_logs` (`entity_type`, `field`);
