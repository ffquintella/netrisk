START TRANSACTION;

-- T504 -- documentation files of a business process. Pure DML: Structure/129.sql added
-- nr_files.documented_entity_id, its index and its foreign key.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261214111137_EntityDocuments', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '129' where name = 'db_version';

COMMIT;
