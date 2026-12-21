-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T460 (S61 §7.1.1, M71, decision P-4) -- the organisation's default dashboard layout. EF migration
-- 20261218200000_DashboardDefaultLayouts. Version 138 was described for T581 (S77), which is not built;
-- the numbered versions must stay contiguous, so this milestone takes 138 and S77 moves to the next one.

-- One row per dashboard, kept to one by the unique key. `layout` is the JSON the server re-wrote after
-- validating it, and never names a unit; `revision` is the optimistic-concurrency token a save must name.
-- ON DELETE SET NULL: deleting the user who last set it keeps the organisation's default.
CREATE TABLE IF NOT EXISTS `dashboard_default_layouts` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `dashboard_key` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `schema_version` int(11) NOT NULL,
    `layout` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `revision` int(11) NOT NULL,
    `updated_by_id` int(11) NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_dashboard_default_layouts_updated_by_id` FOREIGN KEY (`updated_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_dashboard_default_layouts_updated_by_id` ON `dashboard_default_layouts` (`updated_by_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_dashboard_default_layouts_dashboard_key` ON `dashboard_default_layouts` (`dashboard_key`);
