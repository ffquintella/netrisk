START TRANSACTION;

-- Security-key sign-in, spec S60, M70, T431 -- no rows are written: every account stays in Password with no enrolment
-- required (the column defaults), and a credential registered before this version stays pending until registered again.
-- Pure DML: a CREATE or ALTER here would commit the transaction out from under the rest, and the db_version bump below
-- would stop being the commit point.

INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)
VALUES ('20261203122652_SecurityKeySignInState', '11.0.0')
ON DUPLICATE KEY UPDATE `ProductVersion` = VALUES(`ProductVersion`);

update settings SET value = '121' where name = 'db_version';

COMMIT;
