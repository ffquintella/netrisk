START TRANSACTION;

-- The committee secretary, S65 (M75, T487-T489). Pure DML: a CREATE or ALTER here would commit the transaction out
-- from under the rest, and the db_version bump below would stop being the commit point. Every statement is keyed on a
-- natural key (permission key, role/permission pair), never a literal id, so a replay changes nothing.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261207161020_CommitteeSecretary', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

-- The five permissions. No explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is idempotent
-- and collision-free (Data/81.sql, SchemaUpgradeFilesTest). A permission is not authority (S65 D8): every write also
-- needs the caller to be the committee's serving secretary, acting as the committee (D5), which the server checks.
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('committee_secretary_manage', 'Able to appoint committee secretaries',
        'Appoints and ends the secretary of a risk committee. An appointment is a designation, not a role: it grants no permission by itself.', 1),
       ('committee_meeting_request', 'Able to request committee meetings',
        'Requests, schedules, holds and cancels meetings of a risk committee, only as that committee''s serving secretary acting as the committee.', 1),
       ('committee_minutes_register', 'Able to register committee minutes',
        'Registers the minutes of a held committee meeting and their corrections, only as that committee''s serving secretary acting as the committee. Minutes are never edited.', 1),
       ('committee_resolution_register', 'Able to register committee resolutions',
        'Registers the resolutions of a held committee meeting, only as that committee''s serving secretary acting as the committee. A resolution records a deliberation and never accepts a risk.', 1),
       ('committee_records_view', 'Able to view committee records',
        'Reads a risk committee''s secretary, meetings, minutes and resolutions.', 1);

-- Reading follows reading the committee itself (GET /RiskCommittees is RequireRiskmanagement): every role that holds
-- riskmanagement also reads the committee's records. `role_responsibilities` is keyed (role_id, permission_id), so
-- INSERT IGNORE grants nothing twice.
INSERT IGNORE INTO `role_responsibilities` (`role_id`, `permission_id`)
SELECT rr.`role_id`, p.`id`
FROM `role_responsibilities` rr
JOIN `permissions` src ON src.`id` = rr.`permission_id` AND src.`key` = 'riskmanagement'
JOIN `permissions` p ON p.`key` = 'committee_records_view';

-- The three secretary write keys go to the RiskManager role (product-owner decision 2026-12-07), by role name as
-- Data/106.sql does. Holding them is not authority (S65 D8): the server still refuses every act unless the caller is the
-- committee's serving secretary acting as the committee. `committee_secretary_manage` (appoint and end) is NOT granted
-- to any role: appointing is administrative, and the Admin role passes the attribute.
INSERT IGNORE INTO `role_responsibilities` (`role_id`, `permission_id`)
SELECT r.`value`, p.`id`
FROM `role` r
JOIN `permissions` p ON p.`key` IN ('committee_meeting_request', 'committee_minutes_register', 'committee_resolution_register')
WHERE r.`name` = 'RiskManager';

update settings SET value = '125' where name = 'db_version';

COMMIT;
