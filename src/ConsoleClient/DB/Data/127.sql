START TRANSACTION;

-- T496 (S66) -- the permission that lets a user close a risk past the governance rules, with an explicit opt-in and a
-- written justification on the close. Pure DML: Structure/127.sql is empty and there is no EF migration.

-- Granted to nobody, and implied by nothing: the server counts only a grant made directly to the user, by an administrator.
-- No explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is idempotent (Data/119.sql pattern).
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('risk_administrator', 'Able to close a risk past the governance rules',
        'Lets the user close a risk that Gate A, a missing management review or acceptance, a pending counter-signature or a review asking for another review would refuse, only when the close opts in and carries a written justification. Counts only when granted directly to the user, never through a role or the administrator flag. Every use is recorded in the audit trail.', 1);

update settings SET value = '127' where name = 'db_version';

COMMIT;
