START TRANSACTION;

-- S68 (T519) -- Structure/131.sql added idx_audit_logs_entity_type_field. No data changes: rows written before keep an
-- empty field and are read by their dump.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214160000_AuditLogsEntityTypeFieldIndex', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '131' where name = 'db_version';

COMMIT;
