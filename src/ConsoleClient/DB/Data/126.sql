START TRANSACTION;

-- T428 (S40, connector spec S6 section 8). The engine switch now defaults to `plugin` for every kind, tenable-vm included.
-- Before, a tenable-vm switch that was missing, empty or unrecognised read as `builtin`. This version stores `builtin` for
-- each install that has built-in Tenable connections and such a switch, so it reads after the upgrade what it read before.
-- Pure DML: Structure/126.sql is empty and there is no EF migration. Each statement is guarded by the state it corrects.

-- An existing row reads as the default when it is NULL, blank or not builtin, paused or plugin, trimmed and in any case,
-- as ConnectorEngineRules.Read compares. That covers the empty placeholder SettingsConnectorEngineSwitch inserts.
-- The key is an audited setting (S6 O6.3): the audit row the interceptor would write goes first, on the same predicate.
INSERT INTO `audit_logs`
    (`entity_type`, `entity_id`, `field`, `old_value`, `new_value`, `action`, `user_id`, `actor`, `occurred_at`, `correlation_id`)
SELECT 'Setting', 0, s.`name`, s.`value`, 'builtin', 2, NULL, 'schema-upgrade', UTC_TIMESTAMP(),
       'T428-connector-engine-builtin-pin'
FROM `settings` s
WHERE s.`name` = 'connector_engine_tenable-vm'
  AND (s.`value` IS NULL
       OR LOWER(REGEXP_REPLACE(s.`value`, '^[[:space:]]+|[[:space:]]+$', '')) NOT IN ('builtin', 'paused', 'plugin'))
  AND EXISTS (SELECT 1 FROM `tenable_connections`);

UPDATE `settings`
SET `value` = 'builtin'
WHERE `name` = 'connector_engine_tenable-vm'
  AND (`value` IS NULL
       OR LOWER(REGEXP_REPLACE(`value`, '^[[:space:]]+|[[:space:]]+$', '')) NOT IN ('builtin', 'paused', 'plugin'))
  AND EXISTS (SELECT 1 FROM `tenable_connections`);

-- No row at all: its audit row, then the row. `name` is the primary key, so INSERT IGNORE never overwrites a stored value.
INSERT INTO `audit_logs`
    (`entity_type`, `entity_id`, `field`, `old_value`, `new_value`, `action`, `user_id`, `actor`, `occurred_at`, `correlation_id`)
SELECT 'Setting', 0, 'connector_engine_tenable-vm', NULL, 'builtin', 1, NULL, 'schema-upgrade', UTC_TIMESTAMP(),
       'T428-connector-engine-builtin-pin'
FROM DUAL
WHERE EXISTS (SELECT 1 FROM `tenable_connections`)
  AND NOT EXISTS (SELECT 1 FROM `settings` WHERE `name` = 'connector_engine_tenable-vm');

INSERT IGNORE INTO `settings` (`name`, `value`)
SELECT 'connector_engine_tenable-vm', 'builtin'
FROM DUAL
WHERE EXISTS (SELECT 1 FROM `tenable_connections`);

-- Left alone: an install with no built-in Tenable connection takes the new default, having nothing to orphan, and a switch
-- that already reads builtin, paused or plugin (an adoption in progress or done, or a rollback) keeps its value.

update settings SET value = '126' where name = 'db_version';

COMMIT;
