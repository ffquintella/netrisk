-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- T452 (S61 §7.1, M71) -- each user's dashboard layouts. EF migration 20261218163134_UserDashboardLayouts.
-- Version 137 was described for T581 (S77), which is not built; the numbered versions must stay contiguous,
-- so this milestone takes 137 and S77 moves to the next one.
--
-- One row per user and dashboard; `layout` is the JSON the server re-wrote after validating it, and
-- `revision` is the optimistic-concurrency token a save must name. ON DELETE CASCADE: a layout is its
-- owner's preference and goes with them (LGPD: no retention of its own).
CREATE TABLE IF NOT EXISTS `user_dashboard_layouts` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `user_id` int(11) NOT NULL,
    `dashboard_key` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `schema_version` int(11) NOT NULL,
    `layout` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `revision` int(11) NOT NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `fk_user_dashboard_layouts_user_id` FOREIGN KEY (`user_id`) REFERENCES `user` (`value`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE UNIQUE INDEX IF NOT EXISTS `uq_user_dashboard_layouts_user_id_dashboard_key` ON `user_dashboard_layouts` (`user_id`, `dashboard_key`);
