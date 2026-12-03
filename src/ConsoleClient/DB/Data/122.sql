START TRANSACTION;

-- T463 (S40 §11.4.1) -- the permission of the exceptional regime of the first risk-index profile: approve the first
-- profile without the committee's rite, and publish it. Pure DML: Structure/122.sql is empty and there is no EF migration.

-- Granted to nobody, and only ever directly to a user: the server reads permission_to_user and ignores a role's grant,
-- the administrator flag and the token. No explicit id: INSERT IGNORE keyed on the unique `key` is idempotent.
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('risk_index_exceptional_publish', 'Able to approve and publish the first risk index profile without the approval rite',
        'Exceptional regime of the first profile: approves the first risk index profile without the segregation-of-duties checks, the committee decision and minutes or the Board reference, and publishes it. Valid only while no profile has ever been approved, only as a direct grant to the user, and every use is recorded in the audit trail.', 1);

update settings SET value = '122' where name = 'db_version';

COMMIT;
