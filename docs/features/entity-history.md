# Entity change history (S68)

Every change to a business entity — the `entities` row and every `entities_properties` row — is
recorded with who made it, when (UTC) and the value before and after, and the desktop Entities screen
shows it through a **History** button. Milestone M80, tasks T510–T516 and T519.

> **Approval status.** Recording the properties of a `person` entity (name, email, phone and every
> other property) in the append-only audit trail is a **deliberate retention decision taken by the
> product owner. It is pending approval by the DPO and by the security team** (NRM §5.3.1, LGPD). It is not
> approved; until it is, this document records a proposal that is implemented, not a sanctioned
> processing operation. See [§5](#5-lgpd-the-retention-decision-pending-dpo-and-esi).

## 1. What is recorded

| Change | `audit_logs` row | Code |
|---|---|---|
| Entity created | `Create`, `entity_type = Entity`, the record dump (type, parent, status, author) | `GovernanceAuditInterceptor.RowsFor` |
| Entity deleted | `Delete`, the record dump | same |
| Parent, status or any other column changed | `Update`, one row per column, old → new (`Updated` and `UpdatedBy` are churn) | same |
| Property set | `Create`, `entity_type = EntitiesProperty`, `field = entity:<owner id>`, `Entity=…; Id=…; Type=<key>; Value=<value>` | `EntityPropertyTrail.Dump`, `OwnerField` |
| Property cleared | `Delete`, the same owner field and dump with the last value | same |
| Property changed | `Update`, field `Value`, old → new | `GovernanceAuditInterceptor.EntityPropertyRowsFor` |

Before S68 only `name`, `criticality`, `internetFacing` and `securityClassification` were recorded and
no property of a `person` at all (T241/T242 review). Since S68 every key is recorded, with two limits
(`DAL/Auditing/EntityPropertyTrail.cs`, pinned by `EntityAuditTrailTest`):

- **Cap.** A value longer than 1024 characters is cut there and ends with
  `… [truncated: N characters]`; the desktop shows it as "(truncated, N characters)".
- **Secret-like keys.** A key matching `passw|passphrase|secret|token|api_?key|private_?key|credential`
  or exactly `pin` is recorded as set, changed or cleared with `[redacted]` instead of its value. No
  definition in the shipped `EntitiesConfiguration.yaml` has such a key
  (`TestEveryRiskContextAndConfiguredKeyIsRecordedWithItsValue`); the rule is for one added later.

The property row's own `OldValue` and `Name` columns are never a row of their own: both repeat the
value (`Name` is built from the entity's name), so recording them would store a person's data twice.

**Create rows carry the real id (T511).** MariaDB allocates an entity's id on insert, so its create row
used to name EF's negative placeholder and the entity's history could never show its creation. The
interceptor now re-keys those rows right after the save with one `UPDATE` per row
(`BackFillTemporaryKeys`), best-effort like the rest of the trail. Rows written before 2.71.0 keep the
placeholder. Proven on MariaDB by `DAL.IntegrationTests/EntityHistoryIntegrationTests`.

**Property rows are found by their owner (T519).** A property's create and delete rows carry
`field = entity:<owner id>` (a colon never appears in a column name, so it cannot be mistaken for one), and
the history seeks them through `idx_audit_logs_entity_type_field` (database version 131, `Structure/131.sql`,
EF migration `20261214160000_AuditLogsEntityTypeFieldIndex`). It used to match `Entity=<id>;` in the text
of every property dump in the table, which grew with all property churn. Rows written before keep an empty
field and are still matched by their dump; that set no longer grows and its read is capped at the request's
`limit`. A property saved with its new entity has its owner field re-keyed with the ids
(`TestTheHistoryReadsPropertyRowsByTheirOwnerField`, `TestAPropertySavedWithItsNewEntityIsOwnedByTheRealIdAndSoughtByTheIndex`).

**One request, one change set (T512).** `POST`, `PUT` and `DELETE /Entities` save the entity and each
property through separate contexts; each request opens an `AuditCorrelation` scope so every row it
writes shares one `correlation_id`. `EntityHistoryTrailControllerTest`, `TestSavesInsideAChangeSetShareOneCorrelationId`.

## 2. Reading it

`GET /Entities/{id}/History?limit=1..5000` (`EntitiesService.GetHistoryAsync`), newest first, one
`EntityHistoryEntryDto` per change: UTC instant, action, property key (empty for the record itself),
old and new value, actor, correlation id and a risk-context batch's justification.

- **Permission:** `entity_risk_context` or `entities_manage`, or the Admin role; otherwise 403
  `entity_history_requires_permission` (`TestAPersonsHistoryNeedsTheEntityPermission`).
- **Scope:** an entity outside the caller's subtree is a 404, exactly like a missing one
  (`TestAPersonsHistoryOutsideTheReadersSubtreeIsNotFound`).
- **Deleted entities (T513):** readable with global scope only, the deletion last; a scoped caller gets
  the 404 (`TestADeletedEntitysHistoryIsReadWithGlobalScopeOnly`).
- **The generic trail does not serve it (T513):** `GET /AuditTrail/Entity/{id}` and
  `/AuditTrail/EntitiesProperty/{id}` answer 400 `use_entity_history`. That reader's policy is
  `riskmanagement`, which is not the entity history's rule, and it would hand a person's email to
  anyone holding it (`EntityHistoryTrailControllerTest.TestTheGenericTrailRefusesTheEntityMap`).

## 3. The desktop History dialog (T514)

The Entities screen's toolbar has a **History** button (`subButton type3`, the information/query class
of [ui-standard §4.1](../ui-standard.md)), enabled when an entity is selected and the user holds either
entity permission (`EntityAccess.CanReadHistory`). It opens `EntityHistoryDialog`: change set, date in
local time, author, action, property (by its label in the entity's definition), old value, new value
and justification, with a property filter and an author filter, a loading ring, an empty state, a
no-match state and an error banner that names the cause (403, 404 or retry). A parent or a
`Definition(...)` value reads as the entity's name, a choice as its label, a boolean as Yes/No. A
person's history carries a notice that it holds personal data. The labelling is
`GUIClient/Tools/Entities/EntityHistory.cs`, tested headless by `EntityHistoryTest`.

## 4. Known limits

- Deleting an entity removes its property rows by the database's cascade, so they get no row of
  their own; their last values are in the trail from when they were set.
- The legacy JSON `audit` table (`AuditableContext.BeforeSaveChanges`) has always copied every
  entity property, a person's included, and is not changed here.
- The Risk context tab's "last changed" column (`LatestContextChangesAsync`) still matches the text of
  every property create/delete dump for the three risk-context keys; not changed here.
- Not observed against a running API or desktop client; UI tests not run (S54 §3).

## 5. LGPD: the retention decision, pending DPO and security team

- **What:** a person's name, email, phone, link type and status and every other property, with every
  earlier value, are kept in `audit_logs` together with who changed them.
- **Why:** the product owner requires every change to an entity to be traceable, people included.
- **Who decided:** the product owner. **Pending:** DPO validation of the LGPD premises (purpose, legal
  basis, retention) and security-team verification (NRM §5.3.1, §5.4.2 — auditing is a basic security
  component). Recorded as T516, open.
- **Deletion:** no product action, endpoint or screen deletes or edits an `audit_logs` row. The only
  removal is the retention pass (`AuditTrailService.ApplyRetentionAsync`, run by
  `GovernanceRetentionJob`), which deletes rows older than `audit_log_retention_days` (default 1825
  days, five years). There is no per-person erasure: deleting a person's entity, or a data subject's
  erasure request (LGPD art. 18, VI), leaves their earlier values in the trail until that retention
  removes them. The append-only property is the application's, not a database restriction: the
  application account can still `DELETE` from `audit_logs`, which the corporate security norm asks to be enforced
  by the database — an open point for the security team.
- **Who reads it:** only through `/Entities/{id}/History`, under the permission and scope above.
- Change document: [docs/security/changes/2.71.0-historico-de-entidades-documento-de-mudanca.md](../security/changes/2.71.0-historico-de-entidades-documento-de-mudanca.md).
