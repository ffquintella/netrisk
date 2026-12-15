START TRANSACTION;

-- S69 (M81, T528) -- Structure/132.sql created vulnerability_filter_views; no rows are written to it. Pure DML: a CREATE
-- or ALTER here would commit the transaction out from under the rest, and the db_version bump below would stop being
-- the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261215115609_VulnerabilityFilterViews', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

-- The permission a write whose result is a shared view needs. Creating, editing and deleting a personal view needs
-- nothing beyond reading findings. No explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is
-- idempotent and collision-free (Data/104.sql pattern).
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('vulnerabilities_share_views', 'Able to share saved findings views',
        'Creates a saved view of the findings list that every user who reads findings sees, edits one of the user''s own views that stays shared, and shares a personal one. A user still edits and deletes only the views they own.', 1);

-- The grant, by role name and permission key, never by a literal id; role_responsibilities is keyed (role_id,
-- permission_id), so INSERT IGNORE grants nothing twice. Administrator only: Data/1.sql gives it every permission it
-- seeds and its admin flag already passes this check, so the row keeps that true for an installation that cleared the
-- flag (Data/104.sql). No other role: a shared view is shown to every reader of findings, so who may publish one is an
-- administrator's deliberate grant.
INSERT IGNORE INTO `role_responsibilities` (`role_id`, `permission_id`)
SELECT r.`value`, p.`id`
FROM `role` r
JOIN `permissions` p ON p.`key` = 'vulnerabilities_share_views'
WHERE r.`name` = 'Administrator';

update settings SET value = '132' where name = 'db_version';

COMMIT;
