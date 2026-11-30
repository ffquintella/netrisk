START TRANSACTION;

-- M67, T394 (S57) -- the permission behind plugin sync: the background-job host downloads the plugins the API
-- loaded (GET /plugins/sync/manifest and /plugins/sync/packages/{digest}, T396).
-- Pure DML. There is no DDL in this version (Structure/118.sql is empty, as 103, 104 and 117 are) and no EF
-- migration: the model does not change.

-- Granted to nobody. The Admin role passes every [PermissionAuthorize] by construction, which is enough for
-- diagnosis; the auto-provisioned service user svc-netrisk-jobs (T402) holds it through its own role and nothing
-- else. No explicit id: `key` is the unique natural key, so INSERT IGNORE keyed on it is idempotent and
-- collision-free (the pattern of Data/81.sql and Data/101.sql, SchemaUpgradeFilesTest).
INSERT IGNORE INTO `permissions` (`key`, `name`, `description`, `order`)
VALUES ('plugins_sync', 'Able to download the installed plugins for another NetRisk server host',
        'Lets a NetRisk server host, such as the background-job host, download the plugins the API loaded so that it runs the same set. Combined with the plugins:sync API token scope; a token holding only that scope reaches nothing else.', 1);

update settings SET value = '118' where name = 'db_version';

COMMIT;
