-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- Risk review through an agent, spec agent-mcp-server.md M72 D6, T465/T467 -- the risk that supersedes a closed one.
-- EF migration 20261204133202_ClosureSupersededByRisk.

-- Optional: most closures name no successor. An existing closure keeps NULL.
ALTER TABLE `closures` ADD COLUMN IF NOT EXISTS `superseded_by_risk_id` int(11) NULL;

CREATE INDEX IF NOT EXISTS `idx_closures_superseded_by_risk_id` ON `closures` (`superseded_by_risk_id`);

-- SET NULL: deleting the superseding risk clears the link instead of blocking the delete. Reopening a risk deletes its
-- closure row, and the link goes with it.
ALTER TABLE `closures` ADD CONSTRAINT `fk_closures_superseded_by_risk_id` FOREIGN KEY IF NOT EXISTS (`superseded_by_risk_id`) REFERENCES `risks` (`id`) ON DELETE SET NULL;
