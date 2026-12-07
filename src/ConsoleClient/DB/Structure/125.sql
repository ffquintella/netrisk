-- Re-runnable by design. MariaDB implicitly commits every DDL statement, so this script carries no
-- transaction; every statement is guarded instead, and applying the version again converges on the
-- same schema.

-- The committee secretary, spec docs/features/committee-secretary.md (S65), M75, T487-T489.
-- EF migration 20261207161020_CommitteeSecretary.
--
--   risk_committee_meetings     A meeting of the existing risk committee (D1): closed, never deleted (D7);
--                               version is the concurrency token of schedule, hold and cancel.
--   risk_committee_secretaries  Who holds the seat (D2). is_serving (1, NULL once ended) feeds a unique index:
--                               one serving secretary. user_id is SET NULL, so a deleted account keeps the row.
--   risk_committee_minutes      Insert-only, RESTRICT on the meeting (D7). is_original (1, NULL on a correction)
--                               feeds a unique index: one original per meeting.
--   risk_committee_resolutions  Insert-only resolutions: a deliberation, never an acceptance (D4); SET NULL on the
--                               risk and the decision, so deleting either keeps the evidence.
--
-- Created in reference order: meetings (risk_committees, user) before minutes and resolutions
-- (risks, risk_committee_decisions). No CHECK names a column a SET NULL key may clear.

CREATE TABLE IF NOT EXISTS `risk_committee_meetings` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `committee_id` int(11) NOT NULL,
    `title` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `agenda` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `status` int(11) NOT NULL,
    `proposed_at` datetime NOT NULL,
    `scheduled_at` datetime NULL,
    `held_at` datetime NULL,
    `requested_by_id` int(11) NULL,
    `acting_capacity` int(11) NOT NULL,
    `cancellation_reason` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    `version` int(11) NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_risk_committee_meetings_acting_capacity` CHECK (`acting_capacity` >= 1 AND `acting_capacity` <= 3),
    CONSTRAINT `ck_risk_committee_meetings_cancelled` CHECK (`status` <> 4 OR `cancellation_reason` IS NOT NULL),
    CONSTRAINT `ck_risk_committee_meetings_held` CHECK (`status` <> 3 OR `held_at` IS NOT NULL),
    CONSTRAINT `ck_risk_committee_meetings_scheduled` CHECK (`status` <> 2 OR `scheduled_at` IS NOT NULL),
    CONSTRAINT `ck_risk_committee_meetings_status` CHECK (`status` >= 1 AND `status` <= 4),
    CONSTRAINT `fk_risk_committee_meetings_committee_id` FOREIGN KEY (`committee_id`) REFERENCES `risk_committees` (`id`) ON DELETE CASCADE,
    CONSTRAINT `fk_risk_committee_meetings_requested_by_id` FOREIGN KEY (`requested_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `risk_committee_secretaries` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `committee_id` int(11) NOT NULL,
    `user_id` int(11) NULL,
    `appointed_at` datetime NOT NULL,
    `appointed_by_id` int(11) NULL,
    `ended_at` datetime NULL,
    `is_serving` tinyint(1) NULL,
    `created_at` datetime NOT NULL,
    `updated_at` datetime NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_risk_committee_secretaries_serving` CHECK ((`ended_at` IS NULL AND `is_serving` = 1) OR (`ended_at` IS NOT NULL AND `is_serving` IS NULL)),
    CONSTRAINT `fk_risk_committee_secretaries_appointed_by_id` FOREIGN KEY (`appointed_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_risk_committee_secretaries_committee_id` FOREIGN KEY (`committee_id`) REFERENCES `risk_committees` (`id`) ON DELETE CASCADE,
    CONSTRAINT `fk_risk_committee_secretaries_user_id` FOREIGN KEY (`user_id`) REFERENCES `user` (`value`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `risk_committee_minutes` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `meeting_id` int(11) NOT NULL,
    `content` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `supersedes_id` int(11) NULL,
    `is_original` tinyint(1) NULL,
    `registered_by_id` int(11) NULL,
    `acting_capacity` int(11) NOT NULL,
    `registered_at` datetime NOT NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_risk_committee_minutes_acting_capacity` CHECK (`acting_capacity` >= 1 AND `acting_capacity` <= 3),
    CONSTRAINT `ck_risk_committee_minutes_original` CHECK ((`supersedes_id` IS NULL AND `is_original` = 1) OR (`supersedes_id` IS NOT NULL AND `is_original` IS NULL)),
    CONSTRAINT `fk_risk_committee_minutes_meeting_id` FOREIGN KEY (`meeting_id`) REFERENCES `risk_committee_meetings` (`id`) ON DELETE RESTRICT,
    CONSTRAINT `fk_risk_committee_minutes_registered_by_id` FOREIGN KEY (`registered_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_risk_committee_minutes_supersedes_id` FOREIGN KEY (`supersedes_id`) REFERENCES `risk_committee_minutes` (`id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS `risk_committee_resolutions` (
    `id` int(11) NOT NULL AUTO_INCREMENT,
    `meeting_id` int(11) NOT NULL,
    `risk_id` int(11) NULL,
    `decision_id` int(11) NULL,
    `kind` int(11) NOT NULL,
    `text` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL,
    `registered_by_id` int(11) NULL,
    `acting_capacity` int(11) NOT NULL,
    `registered_at` datetime NOT NULL,
    `created_at` datetime NOT NULL,
    CONSTRAINT `PRIMARY` PRIMARY KEY (`id`),
    CONSTRAINT `ck_risk_committee_resolutions_acting_capacity` CHECK (`acting_capacity` >= 1 AND `acting_capacity` <= 3),
    CONSTRAINT `ck_risk_committee_resolutions_kind` CHECK (`kind` >= 1 AND `kind` <= 4),
    CONSTRAINT `fk_risk_committee_resolutions_decision_id` FOREIGN KEY (`decision_id`) REFERENCES `risk_committee_decisions` (`id`) ON DELETE SET NULL,
    CONSTRAINT `fk_risk_committee_resolutions_meeting_id` FOREIGN KEY (`meeting_id`) REFERENCES `risk_committee_meetings` (`id`) ON DELETE RESTRICT,
    CONSTRAINT `fk_risk_committee_resolutions_registered_by_id` FOREIGN KEY (`registered_by_id`) REFERENCES `user` (`value`) ON DELETE SET NULL,
    CONSTRAINT `fk_risk_committee_resolutions_risk_id` FOREIGN KEY (`risk_id`) REFERENCES `risks` (`id`) ON DELETE SET NULL
) CHARACTER SET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE INDEX IF NOT EXISTS `idx_risk_committee_meetings_committee_id_status` ON `risk_committee_meetings` (`committee_id`, `status`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_meetings_requested_by_id` ON `risk_committee_meetings` (`requested_by_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_minutes_registered_by_id` ON `risk_committee_minutes` (`registered_by_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_risk_committee_minutes_meeting_id_is_original` ON `risk_committee_minutes` (`meeting_id`, `is_original`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_risk_committee_minutes_supersedes_id` ON `risk_committee_minutes` (`supersedes_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_resolutions_decision_id` ON `risk_committee_resolutions` (`decision_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_resolutions_meeting_id` ON `risk_committee_resolutions` (`meeting_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_resolutions_registered_by_id` ON `risk_committee_resolutions` (`registered_by_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_resolutions_risk_id` ON `risk_committee_resolutions` (`risk_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_secretaries_appointed_by_id` ON `risk_committee_secretaries` (`appointed_by_id`);

CREATE INDEX IF NOT EXISTS `idx_risk_committee_secretaries_user_id` ON `risk_committee_secretaries` (`user_id`);

CREATE UNIQUE INDEX IF NOT EXISTS `uq_risk_committee_secretaries_committee_id_is_serving` ON `risk_committee_secretaries` (`committee_id`, `is_serving`);
