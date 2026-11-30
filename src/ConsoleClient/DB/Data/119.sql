START TRANSACTION;

-- T410 (S58) -- the permission that gives a user global entity scope without making them an administrator.
-- Pure DML. There is no DDL in this version (Structure/119.sql is empty, as 117 and 118 are) and no EF migration.

-- Granted to nobody: administrators are global already, and widening anyone else is an administrator's deliberate act.
-- No explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is idempotent (Data/118.sql pattern).
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('global_scope', 'Able to see and write across all entities',
        'Gives global entity scope without administration: every entity and the records with no entity, read and write, as an administrator sees them. It grants no administration and no other permission; the other permissions still decide what the user may do.', 1);

update settings SET value = '119' where name = 'db_version';

COMMIT;
