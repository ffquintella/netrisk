START TRANSACTION;

-- Risk review through an agent, spec agent-mcp-server.md M72 D6, T465/T467 -- no rows are written: every existing
-- closure keeps superseded_by_risk_id NULL.
-- Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below
-- would stop being the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261204133202_ClosureSupersededByRisk', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '123' where name = 'db_version';

COMMIT;
