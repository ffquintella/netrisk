START TRANSACTION;

-- T500 (S67) -- one mitigation per risk. Pure DML: Structure/128.sql replaced `fk_risks` with `uq_mitigations_risk_id`,
-- or stopped the upgrade before this script when a risk had more than one mitigation.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261211120000_MitigationsUniqueRiskId', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '128' where name = 'db_version';

COMMIT;
