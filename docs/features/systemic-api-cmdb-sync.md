# Systemic API for a CMDB synchronisation: external identity, token-writable properties, links, tags and batch

- Status: delivered, pending the ESI and DPO gates — approved 2026-12-22; T681, T682 and T683 shipped in 2.95.0 and
  2.96.0, T684 to T694 and T596 delivered for 2.98.0. Nothing here is approved by the security team or the DPO (see
  *Gates*); the change document is [S82](../security/changes/S82-sincronizacao-cmdb-api-sistemica-documento-de-mudanca.md). Spec S82, milestone M110
  (amended by **D10, T719**, milestone M113, for 2.106.0: a token moves an entity; change document
  [T719](../security/changes/T719-mover-entidade-api-sistemica-documento-de-mudanca.md), gates pending)
  (Track 4). Extends S77 ([systemic-api-entities-hosts.md](systemic-api-entities-hosts.md)); everything S77 decides
  (scopes, confinement, ETag, 404/403 rules, strict bodies, no deletion) stays as written.
- Scope: `Model` (systemic DTOs, scope catalogue), `DAL` (entity external identity, numbered SQL 140; tag key and creation time, 141),
  `SharedServices` (`EntityPropertyPolicy`), `ServerServices` (systemic services, shared link rules), `API`
  (`/Systemic/v1/*`), `GUIClient` (agent link tools delegate to the shared rules), `src/API/EntitiesConfiguration.yaml`
  (2.10 → 2.11).
- Origin: an external collector will keep applications, hosts and organisational units of a CMDB in step with NetRisk
  through the systemic API, idempotently, once a day. Its approved mapping lists the gaps below as N1–N13; this spec
  gives them decisions, contracts and tests. All examples here are invented.

## What already exists (checked 2026-12-22, so nothing is built twice)

| Need | Already in the repository | Consequence for this spec |
|---|---|---|
| Host external identity | `hosts.external_id` / `external_provider` (`Host.Integrations.cs`), the multi-provider `host_external_ids` table, and two identity chains (scanner: external id → IP/hostname; Jira import: external id → MAC → FQDN → hostname → IP) | **Reuse**; expose, do not invent a second model (D1) |
| Host ↔ many applications | `host_application_links` (T291, schema 116), with a `source` ranked by `AssetContextSources` | N13 is mostly API + rules over this table; **no new table** (D5) |
| Entity tags | generic `tags` and `tags_taggees` (`Type` string) | Reuse for N12 (D6); verify the `Type` value for entities in task T689 |
| Per-token rate limit | T586: per token id, default 120/min, issuable up to 100000, `configuration` holders only | **N10 is already delivered**; operational only (D9) |
| Token network allow-list | **T596** (delivered in M110, database version 142) | **N8 is T596**; no new task (D9) |
| `allowedChildren` / `isRoot` on `POST /Entities` | **T518** (open) | N1 depends on it, or enforces it for the systemic routes first (D2) |
| `link_entity_applications` / `assign_entity_responsible` | desktop agent tools (`GUIClient/Agents/Core/Tools`), **T559** open for the link pair | Their rules move to `ServerServices` and the tools delegate (D4); T559 is not duplicated |

Verified gaps: entities have **no** `external_*` columns and **no** tags; the systemic host DTO exposes neither
`environment`, `owner` nor identity; `EditableEntityProperties` is a hard-coded list of four properties
(`SharedServices/DataPolicy/EntityPropertyPolicy.cs`); a type is token-creatable only if every non-nullable property is in
that list, which excludes `organizationUnit` (`mainOrganization`), `subOrganizationUnit` (`parentOrganizationUnit`) and
`itService` (`technicalOwner`); host create deduplicates on IP or FQDN only.

## Goals and non-goals

Goals: a token with `entities:write`/`hosts:write` (and the new link scope) can keep applications, hosts, units and
links in step with an external register — idempotently, with optimistic concurrency, inside its entity scope, with a
bounded blast radius.

Non-goals (unchanged from S77 unless stated): **no deletion**; no write of criticality, internet exposure or
classification; **no creation or edit of `person`** (D2; both allowed since T702); no certificate, database/schema, load-balancer service,
application-to-application integration or change-record modelling (N9: product decision, recommendation below);
no retirement beyond `active=false` on entities and `status=Retired` on hosts (N7, already possible once D3 lands).

## D1 — External identity (N4)

**Entities.** New columns `entities.external_provider varchar(32) NULL` and `entities.external_id varchar(128) NULL`,
unique index `uq_entities_external_provider_external_id` (`NULL` pairs never collide). **Hosts.** Reuse
`hosts.external_provider` / `external_id` (the columns the Jira import writes and the scanner chain reads); lookups also
consult `host_external_ids`, so a host any provider already identifies is found. A non-unique index
`idx_hosts_external_provider_external_id` is added, and uniqueness for hosts is enforced by the service under a MariaDB
named lock (`GET_LOCK`, key = hash of provider + id, 5 s) because legacy rows may already repeat a pair; a census in the
migration task decides whether a unique index is also possible.

Rules, for both resources:

1. `externalProvider` matches `^[A-Za-z0-9._-]{1,32}$`, `externalId` is 1–128 printable characters without control
   characters. Both are given together or not at all.
2. **Reserved providers** (those NetRisk's own importers write — scanner, Jira Assets, vendor integrations, as constants
   next to the importers) are refused to tokens: 400 `provider_reserved`. A token can therefore never claim an object an
   importer owns.
3. Once set, the pair is **immutable** through `PATCH`; the one exception is binding an *empty* pair on an existing host
   or entity (step 6 below), exactly once. The product owner extended the rule to entities after T681 shipped without it,
   so an entity that existed before its register's first sync is bound, not duplicated by the first upsert. Echoing the
   held pair is a no-op, a reserved provider is refused only when a pair would be written, and a pair another record holds
   is 409 `already_exists` (the holder named only when in scope).
4. Read: both fields in summary and detail DTOs; filter `GET /Entities?externalProvider=&externalId=` and the same on
   `/Hosts` (both parameters required together, exact match; result is the usual page, so an out-of-scope match is an
   empty page — not a 404 — exactly like every other filter).
5. **Upsert** `PUT /Systemic/v1/Entities/by-external/{provider}/{id}` and `PUT /Systemic/v1/Hosts/by-external/{provider}/{id}`:
   - not found → create with the `POST` body (the same fields, same limits, same scope rules: a parent or target outside
     the scope is 403 `entity_outside_scope` before existence); `201` + detail + `ETag`;
   - found in scope → update with the `PATCH` field set; **`If-Match` is required** (428 without it, the body carries the
     current `etag` so the caller's next request succeeds; 412 when stale); identical content answers `200` with the
     same `ETag` and writes no audit row (that is the idempotence proof);
   - found outside the scope → **404**, as any read;
   - `If-None-Match: *` makes the call create-only (409 `already_exists` with the id when found).
6. **Bind once** (hosts and entities): `PATCH` with `If-Match`, naming `externalProvider`/`externalId` on a record whose
   pair is empty, writes it, once (200, a new `ETag`, one audit row); from then on the upsert finds the record by it.
   **Host identity chain on create** (no external match): the service looks, among **in-scope hosts only**, for the
   Jira-import order MAC → FQDN → hostname → IP (hostname only when it is unique), so a host a scanner or the importer
   already created is not duplicated. A match answers **409 `host_exists`** with the host id and the matching key; it is
   **not adopted silently** (adoption would be a write on a record the caller never read). The caller `GET`s it and sends
   `PATCH` with `If-Match`, naming `externalProvider`/`externalId`, which binds an empty pair once. From then on the
   upsert finds it by external id.
7. A path `{id}` longer than 128 or with characters outside the id rule is 400 before any lookup.

## D2 — Types creatable by a token (N1)

Config 2.11 gains two declarations (D3 explains the mechanism): `tokenCreatable: true` on a type, and, per property,
`derivedFromParent: true` for the property that mirrors the parent (`mainOrganization`, `parentOrganizationUnit`).
`organizationUnit`, `subOrganizationUnit` and `itService` become creatable (`entities:write`), validated against the
type's `isRoot`/`allowedChildren` (T518) **for the systemic routes even if T518 has not landed**, and against the token's
scope (403 before existence). A creation names `parentId`; the server fills the derived property from it; a body that
names it is 400 `unknown_field`.

`itService.technicalOwner` is a non-nullable **person** reference, and a token cannot set persons. **Recommendation
(Q2):** keep the property non-nullable for people and desktop, and let a token-created service exist with it empty,
marked "owner pending" by the server (a computed read flag the desktop already renders for incomplete items), until a
person assigns it. The alternative — making it nullable for everyone — changes desktop validation and is rejected here.

`person` stays **not creatable and not editable by tokens**. The collector's rule that would create people (and assign
them as responsible) stays disabled; the DPO's decision is recorded as pending (see *Gates*).

**Amended by T702 (2026-12-28), by the product owner's decision.** `person`, `organization` and
`securityClassificationLevel` are created by a token like any other type. The floor that refused the three whatever the
configuration said is removed, from the loader and from the routes; configuration 2.13 marks them `tokenCreatable`, with
`tokenWritable` on a person's `name` and `derivedFromParent` on a level's `mainOrganization`. The general rules apply
unchanged: scope before existence, `isRoot`/`allowedChildren` (so an organization, a root only, needs global scope),
writable properties, external identity, audit. By a second decision of the same day a token also **edits** a person as it
does any other entity: the 403 `entity_protected` is gone from `PATCH`, the by-external `PUT` (a repeat is 428, then 200,
as D1 says), the batch and the link routes, where a person now answers 400 `links_not_supported` as any type without the
link does. Of a person's properties only `name` is writable, and a person is still answered by id and name only. Tests:
`SystemicEntityTokenCreationTest`, `SystemicBatchTest.TestAPersonIsCreatedAndEditedInABatch`,
`EntityTokenCreationConfigurationTest`.

**Delivered (T683).** Q2 was approved as recommended. Where the delivery differs from or adds to the text above:

- 2.11 also declares `tokenCreatable` on the three types a token already created (`application`, `applicationModule`,
  `organizationData`), so the code rule "every required property is token-writable" and the hard-coded exclusion list are
  gone; `creatable` in `Types` is the configuration's, never below a floor of `person`, `organization` and
  `securityClassificationLevel` (the floor was removed by T702).
- The loader refuses `tokenCreatable` on those three (and any protected type; until T702), on a type with a required property a token
  create could not fill, `derivedFromParent` on a property that is not an entity reference or that a token writes, and a
  required derived property on a root type. With no API start-up check yet (D3, T684), a refused configuration fails every
  entity read and write.
- The derived property holds the **direct** parent's id, as the desktop's `"Parent"` default stores it: a sub-unit under a
  sub-unit holds the parent sub-unit in `parentOrganizationUnit`. A required property the body leaves out takes its literal
  default (`itService.isActive` → `True`), as the Entities screen fills it.
- "Owner pending" is `ownerPending` on the entity detail, true while a required `Definition(person)` property holds no
  value. No persistence allowance was needed: the systemic create writes its rows directly, and `POST`/`PUT /Entities` keep
  requiring the owner, so a person's first save assigns it.
- The `allowedChildren`/`isRoot` refusal keeps the code T588 gave it, 400 `type_not_allowed_here`.

## D3 — Properties writable by token, driven by configuration (N2, N5)

**Chosen:** a per-property attribute in `EntitiesConfiguration.yaml`, `tokenWritable: true`, with the property's own
type and `maxLength` as the limit; `EntityPropertyPolicy` builds the editable set from the configuration instead of the
hard-coded four, and `GET /Systemic/v1/Entities/Types` reports, per type, `creatable`, and per writable property its key,
type and limit. No `if` per type anywhere. **Rejected:** a second list in code (it drifts from the YAML — the reason
S77 D5 moved the policy server-side).

Guard (a test, not a convention): the configuration loader refuses `tokenWritable` on any property that is a person
reference, a classification, a criticality or internet-exposure property, or a credential-like name
(`EntityPropertyPolicy.Screen`). A violation fails `EntitiesConfigurationTokenWritableTest` and the API start-up check.

`application` in 2.11:

| Property | Type / limit | N |
|---|---|---|
| `name` (300), `technology` (300) | existing | — |
| `environment` | text ≤ 64 | N2 |
| `active` | boolean (`true`/`false`, no coercion; strings are 400) | N2 |
| `description` | text ≤ 4000 | N5 |
| `url`, `repository` | URL ≤ 2000, `http`/`https` only, through `Tools.Security.ExternalUrlPolicy` | N5 |
| `version`, `origin`, `cloud` | text ≤ 64 | N5 |
| `usesAI` | boolean | N5 |

`criticality`, `internetFacing`, `securityClassification` and `responsible` remain **outside** `tokenWritable`
(`responsible` has its own endpoint, D4). The new properties are additive: existing rows read as empty, the desktop
renders them by configuration, and older clients ignore them. Withheld-property accounting in the detail DTO is unchanged.

**Delivered (T684, N2 only; N5 is T692).** Where the delivery differs from or adds to the text above:

- The configuration is **2.12**, not 2.11 (2.11 shipped with T683). `environment` and `active` already existed on
  `application`, so only `tokenWritable` was added: on them and on `name`, `description`, `objective` and `technology`
  wherever a token wrote them before (every type but `person`, whose `name` T702 added).
- The limit is the property's `maxSize`. For the four existing properties that is 250 on every type — the limit a token
  already met, as the service took the tighter of the old 300/4000 and `maxSize` — so nothing a token could write is now
  refused. A text property declared `tokenWritable` must have a `maxSize` from 1 to 4000.
- `Types` keeps `writableProperties` (keys) and adds `writablePropertyDetails` (`key`, `type` as `text`/`boolean`,
  `maxLength`), so the existing field keeps its shape. A flag is stored `true`/`false`, as the desktop's form saves it; a
  stored `True` already holds `true`. A field some type writes and this type does not declare is 400 `invalid_field`.
- The guard is `EntityPropertyPolicy.TokenWritableRefusal`, run by the loader and by `EntitiesConfigurationStartupCheck`
  (tested by `EntitiesConfigurationTokenWritableTest` and `EntitiesConfigurationStartupCheckTest`). It also refuses a name
  the policy does not declare safe to return (a token must read back what it writes, so the ETag covers it), a derived
  property, and any type but `String`/`Boolean`. The agent tools keep `EditableEntityProperties` until T685.

**Delivered (T692, N5).** Where the delivery differs from or adds to the text above:

- Still configuration **2.12** (unreleased since T684). The seven properties are added to `application`, all nullable, so
  an application saved before reads as it did and keeps its ETag. `description` is a property, as on every type (there is
  no entity column); `application`'s takes `maxSize` 4000 while the other types keep 250.
- **The URL and one-line rules are attributes, not types.** `format: Url` on a `String` makes it the `url` kind, and
  `singleLine: True` refuses line breaks and tabs in a token's text (`version`, `origin`, `cloud`; a URL is always one
  line). The desktop form and `EntitiesService.ValidatePropertyList` keep reading a `String`, so nothing else changes;
  a `Url` *type* was rejected because that validation refuses unknown types. The kind map holds one line per kind, keyed
  by type and format; the loader refuses an unknown format, a format on a flag and a URL without a `maxSize` of 1–4000.
- **A URL** passes the text rules on one line (length, control and formatting characters, a value that reads like a
  credential, `?token=…` included), then `ExternalUrlPolicy.TryParseOpenable` (absolute, `http`/`https`, no white space),
  then carries no `UserInfo`. Stored as sent (trimmed), never normalised; `""` clears it; a refusal never echoes it.
- **Types.** `writablePropertyDetails` gains the `url` kind and a `singleLine` member on every entry (added, so the
  existing shape stands). The six new names join `SafeEntityProperties`; none matches a credential, contact or person-only
  name rule (asserted), so `Screen` needed no exception.
- **Gaps.** The desktop applies neither rule, so a person may store any text where a token may not (the API returns it as
  data; nothing opens it). A URL with a run of 32+ base64-alphabet characters holding a digit reads like a key to the
  existing value screen and is refused, as any such text is — a false positive for long versioned paths (follow-up).
- **Tests.** `SystemicApplicationDescriptiveFieldsTest` (API.Tests, 65), the batch case in `SystemicBatchTest`,
  `EntitiesConfigurationTokenWritableTest` and `EntityPropertyPolicyTokenWritableTest` (loader and policy), and
  `SystemicApplicationDescriptiveFieldsMariaDbTests` (limits round-trip, an equal upsert writes no audit row).

## D4 — Responsible and application links (N3)

The rules live today only in the desktop agent tools. They move to `ServerServices` (`EntityLinkRules`: allowed
property, count limits, type match, scope, withheld handling), the agent tools delegate to them (as S77 did with the
property policy), and the systemic endpoints call the same code. T559's tool pair is therefore finished on top of it, not
re-implemented.

| Route | Verb | Scope | Body / limits |
|---|---|---|---|
| `/Systemic/v1/Entities/{id}/Responsible` | POST | `entities:links` | `{ personIds: [1..5] }`, ids of **existing** people; `If-Match` on the entity |
| `/Systemic/v1/Entities/{id}/Responsible?personId=a&personId=b` | DELETE | `entities:links` | 1–5 repeated query values (no body: proxies drop DELETE bodies); `If-Match` |
| `/Systemic/v1/Entities/{id}/Applications` | POST | `entities:links` | `{ applicationIds: [1..20] }`, entities of type `application`; only for a type whose configuration has exactly one multi-valued `Definition(application)` property an agent may read (itService, businessProcess, subProcess) |
| `/Systemic/v1/Entities/{id}/Applications?applicationId=…` | DELETE | `entities:links` | 1–20 repeated values; `If-Match` |

- **Scope: a new `entities:links`** (required permissions `asset`, `entities_manage`; optional `global_scope`) rather than
  reusing `entities:write`. Linking people is the DPO-sensitive half of the integration; a token that only keeps
  descriptive data must not gain it by default, and the collector's token receives it only after the decision. Confinement
  and `ApiTokenScopeCatalog` get the new row; nothing in an existing token changes.
- The entity is 404 outside the scope; every linked person or application must be inside the scope (403
  `entity_outside_scope` before existence). Adding beyond the property's maximum (responsible: 5 in total) is 409
  `limit_exceeded`; an id that is not a person (or not an application) is 400 `wrong_type`; duplicates are a no-op.
- **Person data:** responses carry the entity detail only; a person is identified by id and shown by name, never with
  contact or other personal properties (the existing person floor in `EntityPropertyPolicy`). The same-name hint of the
  agent tool becomes the response's `homonymHint` (the other person's parent unit name, only when two people in scope share
  a name), so a caller choosing by name can tell them apart; the call itself always names ids.
- Both verbs are idempotent set operations (add what is missing / remove what is present); the ETag changes only when
  the set does.

**Delivered (T685–T687).** The DPO decision on linking people is still pending. Where the delivery differs from or adds
to the text above:

- `EntityLinkRules` lives in `SharedServices/DataPolicy`, not `ServerServices`: the desktop cannot reference
  `ServerServices`, and `GUIClient.Tests` compiles the `DataPolicy` sources (as for the property policy). Each caller keeps
  its own wording. The total of 5 responsible people applies to the API only: the agent tools write through the screen's
  `PUT`, which has none, so they behave as before. Applications have no total, so `limit_exceeded` never applies to them.
- The answer is the entity detail with the ETag a `GET` computes, plus a `links` member that no other route returns:
  `property` and, for each id named (once, in the order named), `id`, `name` (null when withheld), `status`
  (`added`, `already_linked`, `removed`, `not_linked`) and `homonymHint` when it applies. The hint is the namesake's own
  unit, only when that unit is in the caller's scope.
- Checks run in this order: 404, 403 `entity_protected` (a person's record; removed by T702), 400 `links_not_supported` (409
  `type_not_configured` for a type no longer configured), 428/412, 403 per target, 400 `wrong_type` (also an id that
  names nothing, under a global scope), then 409 `limit_exceeded` or `required_property` (removing the last value of a
  required property). An entity naming itself among its applications is refused before anything is read.
- A token with only `entities:write` gets 403 on the link routes, and a links-only token gets 403 on every other entity
  route (`ApiTokenScopeConfinementTest`). A dangling reference to a deleted person cannot be removed through the API.

## D5 — A host with several applications (N13)

**Chosen:** keep `hosts.entity_id` as the **primary** link and use `host_application_links` for the rest; no new table.
The systemic DTOs gain `entityIds` (primary first, then the others, **only entities inside the token's scope**), the
`POST`/`PATCH`/`PUT by-external` bodies accept `entityIds` (1–20, all in scope, each an `application`), and the invariant
`entityId ∈ entityIds` holds (omitting `entityId` keeps the current one, or takes the first on create). Links the token
writes are stamped `source = systemic-api` (new constant, rank 1, equal to `cmdb`, so a person's `manual` link is never
overwritten, and the stale importer's rows are replaced only by the same rank). A token removes only links it wrote
itself (`systemic-api`) to entities it can see: a `cmdb` link (a peer register's) and a `manual` one are never removed, and
links outside its scope are kept and stay invisible to it.

**Visibility is not widened in this spec.** The DAL query filter and token scope still follow `hosts.entity_id` (the
primary). Making a host visible to everyone whose scope reaches *any* linked application would reveal, to scoped people
and tokens today, hosts that the Jira import already linked — a security-relevant change that needs the security team's
decision (Q3, recommendation: yes, in a later change with a census of affected hosts). Effects checked in code during T688:
risk by host and the full-mode linkage chain already read `host_application_links` (T284/T291), so they need no change;
the Hosts screen shows the extra links read-only; tests assert that finding counts and risk values are identical before
and after.

**Migration.** No schema change expected (verify the table's unique index on `(host_id, entity_id)` and its source
column in T688). Existing clients keep `entityId` working; the new field is additive. No data is moved or lost.

**Delivered (T688).** Q3 is still pending: visibility follows the primary. Where the delivery differs from or adds to the
text above:

- **Storage.** The primary is never a link row; a listed id becomes a `systemic-api` row (no connection, `last_seen_at`
  set). No schema change: version 116 already has `uq_host_application_links_host_id_entity_id` and `source varchar(32)`
  (asserted on MariaDB). `entityIds` lists the primary first, then the visible others in ascending id order.
- **Primary.** Without `entityId`, a create takes the first id and a `PATCH` keeps the current primary; a set that leaves
  the primary out keeps it (the set always holds it), and with `entityId` the primary moves and is in the set whether
  listed or not. `entityId: null` beside `entityIds` is 400 `invalid_field`. The primary keeps `entityId`'s rule (any
  entity in the scope), so a host filed under a unit can echo its set; every other id must be an `application`.
- **Bound and order.** 1–20 ids counted as sent (T686's rule; a duplicate is then ignored), refused before any lookup;
  then the scope of every id (403 before existence), then the primary's existence, then each other id's type (400
  `wrong_type`, also for an id naming nothing).
- **Writers.** `AssetContextSources.SystemicApi` ranks 1, with `cmdb`. A listed id with no row gets the token's; the
  token's own row is confirmed (`last_seen_at` = now); an import's row is claimed in place (source, connection cleared,
  `updated_at`), so it is confirmed by the register that still states it instead of ageing out when the import stops; a
  `manual` row is never claimed, refreshed or removed. Removal takes only the token's own rows it sees: a replacing
  `PATCH` never removes a `cmdb` row (a peer of the same rank, which the import owns and would otherwise lose on the
  token's say-so) nor a `manual` one (S82 review; `SystemicHostEntityLinksTest.TestAPatchReplacesTheSetTheCallerSees`).
- **Confirmation is not an audit event.** `host_application_links.last_seen_at` alone joins `AuditableContext`'s
  audit-neutral columns (the governance trail already ignored it), so a daily upsert that confirms its links writes no
  audit row and keeps the ETag. This also stops the Jira import writing one `audit` row per confirmed link per run.
- **ETag.** The visible non-primary ids are hashed only when there are any, so a host without them keeps its tag and no
  held ETag is invalidated by the upgrade; a host with an import's links gets a new tag once.
- **Jira import.** It used to claim any row of its rank, so a `systemic-api` row the register reported was re-sourced to
  `cmdb` and removed by the next run that no longer named it. It now leaves a peer writer's row alone
  (`AssetContextSources.IsPeerOf`). A token's replacing `PATCH` no longer removes an import's row, so two registers that disagree about one pair
  no longer flip it daily: the import's row stays until the import itself stops naming it.
- **Risk and screens.** The full-mode collector reads every non-`manual` row through the CMDB-REL window, so a token's link
  counts and ages exactly as an import's; finding counts read no link at all. `RiskIndexFullModeTest` asserts that a link
  whose writer alone changes moves no row of either mode and no finding count. **Departure:** the Hosts screen does not
  show the extra links — neither `/Hosts` nor the desktop host model carries them, so it is not a read-only addition but a
  new API field, client and view (follow-up). The `GET /Systemic/v1/Hosts?entityId=` filter still matches the primary only.

## D6 — Tags on entities (N12)

Reuse `tags` + `tags_taggees` (`Type` = the entity taggee type; if none exists, the task adds one constant, no schema
change). The systemic body field is `tags`: at most 10, each matching `^[a-z0-9][a-z0-9._-]{0,63}$` (lower case, one line,
≤ 64), a **replace-the-set** field on `POST`, `PATCH` and `PUT by-external`; part of the ETag; returned in summary and
detail. Filter: `GET /Entities?tag=a&tag=b` (up to 5, AND). A token creates tag rows with the same pattern and a global
cap (setting `systemic_api_max_new_tags_per_day`, default 100) so a bad run cannot fill the shared `tags` table; the first
intended tag is `no-front-in-cmdb`-style labels chosen by the integrator (the collector uses its own name).

**Delivered (T689).** Where the delivery differs from or adds to the text above:

- **Schema (departure).** "No schema change" did not hold. `tags_taggees` had no key, so EF could neither write it nor
  seed it in memory, and the daily cap needs to know when a tag was created. Version 141 (below) adds
  `tags_taggees.id` as the primary key, `tags.created_at` (null for legacy rows) with `idx_tags_created_at`, and the
  setting. The taggee type is the new constant `entity`; nothing else in NetRisk reads or writes these tables. Deleting an
  entity now removes its taggee rows.
- **Body.** At most 10 names, counted as sent (T686's rule), then duplicates collapsed. Names are taken exactly as sent,
  never trimmed or case-folded; `null` is 400 `invalid_field`, `[]` clears, a name that reads like a credential is
  refused as any other text is. Tags read back distinct, in ordinal order. A body without `tags` leaves them as they are.
- **Filter.** `?tag=` up to 5 times, counted as sent, each matching the pattern, otherwise 400 `invalid_parameter` before
  anything is read. A name no row holds and a name only out-of-scope entities carry give the same empty page; there is
  no catalogue of tags.
- **Collation.** `tags.tag` compares case- and accent-insensitively, so a legacy `PCI` is reused for `pci` and read back
  as `pci`, and a name that differs from an existing one only by accents is 409 `tag_conflict` (no second row could be
  stored). A creation that loses a race to another writer takes the winner's row.
- **Cap.** The tags created in the last 24 hours across every caller, not since midnight. The setting is read as a whole
  number from 0 to 10000 (0 = existing tags only; anything unreadable = 100). A request that would pass it is 409
  `tag_quota_exceeded` and writes nothing. The cap is **soft**: concurrent writers can pass it by up to 10 new tags per request (the
  count and the insert are not serialised), and tags created by a request whose entity save then fails remain as orphans
  and count against it.
- **People.** A `person` is never tagged: its writes are 403 `entity_protected` as before, and one that carries a tag
  written elsewhere reads `[]`, hashes none and is left out of `?tag=`. *Amended by T702:* the writes are accepted and
  stored like any entity's; the reading is unchanged.
- **ETag.** Tags are hashed only when there are any, so an entity without them keeps its tag.
- **Residual.** When the cap is reached, the 409 tells a caller that a guessed name does not exist yet, and
  `tag_conflict` says an accent variant does. Two writers adding the same new link to one entity at the same moment: the
  loser's `tag_taggee_unique` is answered 412 `precondition_failed` with the current ETag (review fix; it was a 500).
- **Tests.** `SystemicEntityTagsTest` (API.Tests, 49), `EntityTagDeletionTest` (ServerServices.Tests),
  `SystemicEntityTagsSchemaTest` (ConsoleClient.Tests, 3), `SystemicEntityTagsMariaDbTests` (DAL.IntegrationTests, 5 tag
  cases: round trip and a no-op without an audit row, the collation, the lost race, the 24-hour window, the upgrade).

## D7 — Host fields and batch (N6)

`environment` (≤ 64) and `owner` (≤ the column length, ≤ 255) join the host body, summary and ETag (columns exist). A
host written by a token keeps `source = systemic-api` for its own fields and never overwrites a field an import owns
(`criticality_source` precedence unchanged).

**Delivered (T690; the batch is T691).** Where the delivery differs from or adds to the text above:

- **Fields.** `environment` (64) and `owner` (255, the column's length) on `POST`, `PATCH` and the by-external `PUT`, the
  summary and the detail. The same rules as `fqdn`, `os` and `comment` (trimmed, `""` clears, `null` is 400,
  credential-like values refused), and one line: a line break or tab is 400 `invalid_field`. No schema change.
- **Import ownership.** No column records who wrote these two fields, so ownership is decided by the host's own
  identity: the Jira Assets import writes both on every run it matches a host, so on a host it holds a token's different
  value is 409 `field_owned_by_import` and nothing is written. Sending the stored value back is no change. A host a token
  created keeps `source = systemic-api`; `criticality_source` is untouched. **Gap:** a token can still overwrite the
  other host fields that import writes (`hostName`, `ip`, `fqdn`, `os`, …), as before T690 (follow-up).
- **ETag.** Both are hashed only when either is set, so a host without them keeps its tag.
- **Personal data.** `owner` is free text and may name a person from the external register (a DPO item, listed in the
  change document by T693).
- **Tests.** `SystemicHostContextFieldsTest` (API.Tests, 24) and the host case of `SystemicEntityTagsMariaDbTests`.

`POST /Systemic/v1/Batch`, scopes `entities:write` **and** `hosts:write` (S77's attributes are an AND, so the batch
token holds both), body `{ items: [ { op, … } ] }`, `op` ∈ `put-entity`, `put-host`, `patch-entity`, `patch-host` (the
same bodies, paths and `If-Match` as the single routes; no ops for links or deletion in this version — links keep their
own scope).

- Maximum **200 items**, body ≤ 2 MiB, 60 s deadline; items run **sequentially in array order** (so a unit precedes the
  application that names it); **no global atomicity**.
- Response `200` with `{ results: [ { index, status, etag?, id?, error? } ] }` — the status each single call would have
  returned (201, 200, 400, 403, 404, 409, 412, 428). A malformed envelope (not JSON, over limits, unknown `op`) is a 400
  for the whole request and nothing runs; unprocessed items after the deadline return `408 not_processed`.
- Every item re-checks its own permission, scope and ETag; an item the token's scopes do not cover is 403
  `scope_missing`. One audit row per written item: "<login> via api token <keyId>".
- Rate limit: a batch is **one request** for the limiter; the 200-item cap is the bound. (The collector's other calls keep
  using the token's own limit, D9.)

**Delivered (T691).** Where the delivery differs from or adds to the text above:

- **Item shape.** `{ op, provider, externalId, ifMatch?, ifNoneMatch?, body }` for the `put-*` ops and
  `{ op, id, ifMatch?, body }` for the `patch-*` ops: the path's identifiers under their path names, the headers as
  strings, the single route's body nested under `body` (flattening it would collide with body field names). Field names
  are case-insensitive as on the single routes; `op` values are exact.
- **Envelope before anything runs.** Not JSON, `items` missing or empty, more than 200 (400 `batch_too_large`), an
  unknown `op` (400 `unknown_op`), an unknown, repeated or missing item field, a non-object `body`: 400 naming `items[i]`.
  Over 2 MiB is 413 `batch_too_large`, a non-JSON content type 415 `unsupported_media_type`. A bad *value* inside `body`
  is that item's own 400 from the single route.
- **Results.** On success `id`, `etag` and `body` (the single route's answer); otherwise `error`, the single route's
  refusal body (`etag`, `id`, `matchedBy` included). An unexpected failure is that item's 500 `internal_error`, logged
  with the item's index and op, never its body; the items after it run. A client abort stops starting items (408).
- **No cross-item references.** An application under a unit created in the same batch needs the unit's id; the
  integrator sends the unit, reads its `id` and names it in the next batch. Order still matters because a later item
  sees earlier writes (the token's scope is recomputed per item, so a new unit is in scope at once). Rejected: `$ref`
  or external-identity parents, a second resolution path the single routes do not have.
- **Authorization.** The action declares both write scopes and the four permissions its items need. Those are read by
  reflection from the single routes' own attributes (`SystemicBatchAuthorization`), so the two cannot drift, and each
  item is checked again against them (`scope_missing`). Because the endpoint requires the union, the per-item refusal is
  defence in depth, reachable only if a single route's declaration narrows.
- **Audit.** Every row a written item produces (the entity, its property rows, the host) carries
  "<login> via api token <keyId>" — several rows per item, not one.
- **Tests.** `SystemicBatchServiceTest` (ServerServices.Tests, 38), `SystemicBatchTest` (API.Tests, 22), 5 rows in
  `ApiTokenScopeConfinementTest`, the batch case in `ApiTokenScopeInventoryTest`, `SystemicBatchMariaDbTests` (200
  items on MariaDB, then the replay). Observed against a running API in T694 (below).

## D8 — Out of scope, with the recommendation asked for (N7, N9, N11)

N7: `active=false` (D3) and host `status=Retired` already retire; nothing more. N11: deletion stays forbidden.
**N9 recommendation:** do **not** model database schemas or change records now (high volume, no use in the risk index);
model certificates and application-to-application integrations only when a risk use case consumes them; load-balancer
virtual servers are a host service (`POST …/Services`) if ever needed. Product decision, not made here.

## D9 — Token network list and rate limit (N8, N10)

N8 is **T596**, delivered in M110: a token may carry up to 20 IPv4/IPv6 addresses or CIDR ranges (`allowed_networks`,
database version 142), set at issue, kept by rotation and replaced through `PUT /ApiTokens/{id}/allowed-networks` (an owner
may only narrow it, through `/ApiTokens/mine/{id}/allowed-networks`). A request from outside is 401 before the token is used,
like any invalid token, and logs one Warning per token per hour. The address checked is the connection's, as for
`last_used_ip`; behind a proxy that is the proxy's, and trusted-proxy configuration is T696. Issue the synchronisation token
with the CMDB host's egress address. N10 is delivered by T586: the synchronisation token is issued with
`rateLimitPerMinute` raised (a `configuration` holder sets it; the batch keeps the initial load to ~15 batch calls).

## D10 — Moving an entity (T719)

**Problem.** A collector computed the wrong parent for entities it created (an IT service under one unit that belongs
under another) and could not correct it: `PATCH` refused `parentId`, a `PUT …/by-external` naming another parent was 400,
and re-creating in the right place was 409 `already_exists`, while a token never deletes. S77 listed "the entity parent"
among the fields a token never changes; this decision amends that line.

**Decision.**

- **A separate scope, `entities:move`** (permissions `asset`, `entities_manage`), declared by no write action — only by
  Whoami — and checked in code by the same `RequireApiScopeAttribute.Admits` rule (`SystemicEntitiesController.MayMove`).
  It widens `entities:write` and is issued only with it: issuance answers 400 `scope_needs_scope` otherwise
  (`ApiTokenScopeCatalog.MissingCompanions`), the desktop issue form says so before sending, rotation keeps it. A person
  is not scope-checked, as on every systemic route. *Rejected:* reusing `entities:write`, because a move changes who sees
  the entity and its subtree, so every token already issued with `entities:write` would have gained it silently.
- **Routes.** `PATCH /Systemic/v1/Entities/{id}` accepts `parentId` (integer ≥ 1, or JSON `null` for the root); the
  update branch of `PUT …/by-external` moves instead of refusing; a batch item follows its single route, with the caller's
  `MayMove` carried into `SystemicBatchCaller`. `type` stays immutable (`PATCH`: 400 `unknown_field`, as before; `PUT`
  with another type: 400 `invalid_field`).
- **Order of checks** (`SystemicEntitiesService.PlanMoveAsync`), all before anything is written, after `If-Match` and the
  entity's own scope (404): new parent in scope (403, before it is compared or looked up — the create's rule; the root only
  for a global caller); the parent the caller sees → no-op (same ETag, no
  row, no audit line, with or without `entities:move`); `entities:move` (403 `insufficient_scope`); old parent in scope
  (403; leaving the root needs a global caller); a `tokenCreatable` type (400 `type_not_movable`, reported as `movable`
  by `Types`); parent exists (400 `parent_not_found`); `allowedChildren` of the parent's type, or `isRoot` for the root
  (400 `type_not_allowed_here`); no cycle (400 `parent_cycle`). Both rules live in
  `ServerServices/Services/EntityPlacementRules`; only the cycle rule (`ClosesCycle`) is shared with the person's flow
  (`EntitiesService.AuthorizeEntityWrite`), which calls it with its own behaviour and order unchanged. That flow does not
  check `allowedChildren` on the server — only the Entities screen and the agent tools do — an older gap tracked as T518.
- **An explicit `"parentId": null`** is compared with the parent the caller sees, not the stored one: the read answers
  `parentId: null` both for a root entity and for one whose parent is outside the scope, so for both `null` is a no-op.
  Otherwise a scoped token could tell a hidden parent (403) from the root (200), and the daily `PUT` of a bound token's
  own unit would be refused. Only where the caller sees the parent does `null` ask for the root (a global caller sees
  every parent).
- **Concurrency.** The ETag and the cycle are checked, then written, with no concurrency token and no row lock: two
  simultaneous writes with one ETag can both pass, and two crossing moves (A under B, B under A) can both pass the cycle
  check and store a cycle. Every systemic `PATCH` and the person's flow already had this race (S77); the move inherits it.
  Not fixed here: a concurrency column on `entities` changes every writer, a re-checking transaction does not serialise
  under REPEATABLE READ without `SELECT … FOR UPDATE` on the row and the ancestor chain (and a MariaDB concurrency test),
  and a lock around token moves alone leaves the person's flow out. The tests prove the sequential case only; the guide
  tells integrators to send related moves one after another.
- **`isRoot` means "may stand at the root"**, not "never has a parent": `itService` is `isRoot` and usually sits under a
  unit, and moves both ways (a global caller).
- **The property that mirrors the parent.** The person's flow does not update `derivedFromParent` properties on a move
  (the desktop edit and the agent's `MoveEntity` send the old value back, so it goes stale — a defect of that flow, left
  alone here). A token can never write that property, so a token move writes the new parent's id into it in the same
  write, as `FillRequired` does on create, keeping the previous value as the old value. *Rejected:* parity with the stale
  value, which would leave a token-created unit naming an organization it no longer belongs to with no way for the token
  to fix it.
- **Descendants.** A move takes the subtree along: descendants keep their parent, so no descendant row is written, their
  ETags do not change, and their derived properties — which mirror their direct parent — stay right. The person's flow
  does the same.
- **Response and trail.** 200 with the detail and the new ETag (header and body; `parentId` is in the ETag), `updatedAt`
  moved by the store, one `Entity` audit row with `Parent` (and any derived property) before and after, actor
  `<login> via api token <keyId>`. A move and other fields in one body land together or not at all.
- **Detection.** `GET /Systemic/v1/Entities/Types` answers `movable` per type (absent before 2.106.0, so its absence
  means "no move"); Whoami lists `entities:move` in `scopes`.

**Tests.** `SystemicEntityTokenMoveTest` (23: success with audit and `ownerPending`, `PUT` move, no-op, 428/412, no move
scope, new and old parent outside the scope, entity outside the scope, missing parent, types the parent refuses, cycle,
root, `null` for a hidden parent, type not movable, subtree and derived property, organization change, move with rename, `type` immutability and
`parentId` validation, person caller, `Types`), `SystemicBatchTest.TestAMovingItemNeedsTheMoveScopeAsItsSingleRouteDoes`,
`ApiTokenScopeConfinementTest.TestTheMoveScopeAloneReachesNoWriteRoute`, `SystemicExternalIdentityTest.TestAPutUpdateAcceptsTheCreateFieldsOnlyWhenTheyMatch`
(its "another parent" case is now `type_not_allowed_here`, a deliberate contract change), `ApiTokenScopeCatalogTest`,
`ApiTokensServiceDelegationTest`, `ApiTokenIssueFormTest.TestTheMoveScopeNeedsTheWriteScope`, and on MariaDB
`SystemicEntityMoveMariaDbTests` (`updatedAt`, stored ETag, audit row, derived property).

**Gates.** ESI (the scope and the two-parent rule; the proposed security level), DPO (a `person` is token-creatable since
T702, so it is movable, which changes who sees the name), DCI and CSI — all pending, in the
[T719 change document](../security/changes/T719-mover-entidade-api-sistemica-documento-de-mudanca.md).

## Database version 140 (described, not written)

Two-step ritual of the repository (EF migration, then numbered files; renumber if another change takes 140 first).
`Structure/140.sql`, no transaction, every statement guarded: `ALTER TABLE entities ADD COLUMN IF NOT EXISTS
external_provider varchar(32) NULL`, `… external_id varchar(128) NULL`, `CREATE UNIQUE INDEX IF NOT EXISTS
uq_entities_external_provider_external_id`, `CREATE INDEX IF NOT EXISTS idx_hosts_external_provider_external_id`.
`Data/140.sql`: `__EFMigrationsHistory` insert with `ON DUPLICATE KEY UPDATE`, the `db_version` bump last, settings
`INSERT IGNORE` for `systemic_api_max_new_tags_per_day`. `string` columns are `varchar`, never `char(n)`. The existing
schema-upgrade tests (idempotence, table references, retry, string column guard) cover it. N13, N12 and the rest need no
schema.

**As delivered:** version 140 holds the entity columns and index (T681). The setting moved to **version 141** with N12's
schema (T689): `Structure/141.sql` adds `tags_taggees.id` (auto-increment primary key), `tags.created_at` and
`idx_tags_created_at`, every statement guarded; `Data/141.sql` inserts the setting with `INSERT IGNORE`, the migration
`20261222200000_SystemicEntityTags` with `ON DUPLICATE KEY UPDATE` and the `db_version` bump, in one transaction.

## Security

- Every new field has a limit; bodies are strict (unknown field 400); `If-Match` on every write; out of scope 404,
  creation outside scope 403 before existence; audit "<login> via api token <keyId>". `ControllerAuthorizationInventoryTest`
  and the confinement tests stay green; every new action declares permission and `[RequireApiScope]`.
- New abuse surfaces and their controls: claiming importer-owned objects (reserved providers, immutability of the pair);
  host takeover by duplicate identity (in-scope-only chain, 409 instead of silent adoption, named lock); shared `tags`
  pollution (pattern, per-entity and daily caps); URL fields (`ExternalUrlPolicy`, scheme allow-list); mass writes
  (batch cap and size, one scope AND, per-item checks); linking people (separate scope, person floor, ids not names).
- Each security claim names its test (list below), per the repository's rule.

## Test plan (one failing test first per behaviour)

Per task, in `API.Tests`, `ServerServices.Tests` and `DAL.IntegrationTests` (Docker, not run without it):
external identity create/read/filter/idempotent upsert (two equal `PUT`s → one row, same ETag, one audit row, mapped to
`SystemicExternalIdentityTest`); 409 `host_exists` for each chain step; bind-once `PATCH`; reserved provider 400; 428 with
current etag, 412, 404 outside scope, 403 before existence; type creatability and `allowedChildren` rejection;
`tokenWritable` guard test and `Types` output; per-field limit tests (name 300, environment 64 → 65 is 400, boolean as
string is 400, URL scheme, tag pattern and caps, `entityIds` 21 is 400); links: 1–5 and 1–20 bounds, wrong type, outside
scope, idempotent set operations, maximum responsible; host primary invariant and invisible out-of-scope links; batch: 200
vs 201 items, mixed results, order dependence, deadline, scope missing; 429 with `Retry-After` on the existing limiter;
legacy token and client compatibility (old body without the new fields still works); `GUIClient.Tests` for the agent
tools delegating to the shared rules; `Packaging.Tests` untouched. UI tests are not run (S54 §3).

## Gates (pending, none presumed approved)

- **Security team (ESI):** the integration mechanism for this token (a network list exists since T596 but is optional
  per token, and behind a proxy it sees the proxy's address until T696; no service-account user type), the new
  `entities:links` scope, the batch endpoint, the `provider_reserved` list, the review of the two basic security
  components changed — the token authentication handler (T596) and `AuditableContext` (T688) — and the security
  verification before production. If Q3 is answered "widen", that authorization change comes back here.
- **DPO:** creation or edit (technically possible since T702) or assignment of people from an external register, and any personal data the register brings,
  including the host's free-text `owner`, which may name a person. This spec delivers the `Responsible` endpoint but the
  integrator keeps it disabled until the DPO decides; no new personal data is returned by any route.
- **Product owner:** Q1 and Q3 below (Q2 was approved). Q3 — widening host visibility through application links — is
  open.

All of them are listed, unsigned, in the change document
([S82](../security/changes/S82-sincronizacao-cmdb-api-sistemica-documento-de-mudanca.md)). D10's gates (ESI, DPO, DCI, CSI)
are listed, unsigned, in the [T719 change document](../security/changes/T719-mover-entidade-api-sistemica-documento-de-mudanca.md).

## Open questions (each with a recommendation)

1. **Q1 — One scope or two for links.** Recommended: `entities:links` separate (D4). Alternative: reuse `entities:write`.
2. **Q2 — `itService` without a technical owner.** Recommended: allowed for tokens, flagged "owner pending" (D2).
   **Approved as recommended; delivered by T683.**
3. **Q3 — Host visibility through links.** Recommended: keep the primary-only rule now, widen later with a census (D5).
4. **Q4 — Upsert without `If-Match` on an existing record.** Recommended: 428 carrying the current etag (D1.5); the
   alternative (accept last-writer-wins) is rejected because it breaks S77's rule.

## Order of delivery

N4 (T681, T682), N1 (T683), N2 (T684), N3 (T685–T687), N13 (T688), N12 (T689), N6 (T690, T691), N5 (T692), N8 = T596,
N10 = none, documentation (T693), running-API observation (T694). T596 shipped after N5, as planned. Each increment builds and passes its tests before the
next; nothing is committed without the user's request.

## Delivered (T693, T694)

**Documentation (T693).** The integrator's guide ([systemic-api.md](../product-guides/systemic-api.md)) gained the daily
synchronisation recipe, the answer-handling, errors and limits tables, and what a register integration must not expect;
the operator's guide ([api-tokens.md](../product-guides/api-tokens.md#10-a-token-for-a-register-synchronisation)) the
recommended synchronisation token; the change document lists the controls with their tests, the residual risks and the
pending gates.

### Observed against a running API (T694)

2026-12-22, a local API and a throwaway MariaDB 10.11 container brought to database version 142 with the console's
`database update`, invented data only (provider `ExampleCmdb`, addresses from 192.0.2.0/24 and 198.51.100.0/24). The
caller was a dedicated non-administrator user whose role held `asset`, `entities_manage`, `hosts` and `hosts_create`,
scoped to one organisation; its token, issued by an administrator, carried `entities:read`, `entities:write`,
`entities:links`, `hosts:read` and `hosts:write`, bound to that organisation, 3000 requests a minute, 170 days. Three
more tokens of the same user tested the low limit (3 a minute), the network list and a token without `entities:links`.
The API process and the container were stopped and removed afterwards. Status codes and fields as seen:

1. **Entity upsert twice.** `PUT …/Entities/by-external/ExampleCmdb/ou-0001` (`organizationUnit`): 201, then 428 whose
   body `etag` equals the header, then with `If-Match` 200 with the **same** ETag; one row holds the pair; no audit row
   was written by the no-op.
2. **IT service and application.** `itService` 201 with `ownerPending: true` and `isActive` filled; `application` 201 with
   `environment`, `active`, a two-line `description`, `url`, `repository`, `version`, `origin`, `cloud`, `usesAI: false`
   and two tags; the next `GET` gave the same ETag and the replay 200 with no audit row. Refused: a `javascript:` URL,
   `active: "true"`, a 65-character `environment` (each 400 `invalid_field`), `criticality` (400 `unknown_field`), a
   stale `If-Match` (412 carrying the current `etag`).
3. **Host upsert twice.** `PUT …/Hosts/by-external/ExampleCmdb/srv-0001` with a MAC, `environment`, `owner`, `entityId`
   and `entityIds` [unit, application]: 201 (MAC normalised to `00-00-5E-00-53-01`, `source` `systemic-api`), 428, 200
   with the same ETag and no audit row; one `host_application_links` row, source `systemic-api`, no connection,
   `last_seen_at` set. Removing and re-adding the link changed and then restored the ETag; 21 ids, an `itService` id, a
   line break and `entityId: null` beside `entityIds` were 400.
4. **409s.** An administrator's host with the same IP: 409 `host_exists` with its `id` and `matchedBy: ip`; with the FQDN,
   `fqdn`; another by MAC (dotted and colon forms) and by host name in another case. The bind-once `PATCH` set the pair
   (200, new ETag), another pair was 400 `identity_immutable`, echoing it 200 with no change, and the next `PUT` 428. A
   reserved provider (`JiraAssets`, any case) was 400 `provider_reserved`; on a host the Jira import holds, a different
   `owner` was 409 `field_owned_by_import` and the stored value echoed 200. On entities: a held pair 409
   `already_exists` naming the holder, bind 200 then 400 `identity_immutable`, `If-None-Match: *` on a held pair 409 with
   its id, a retype 400. A lock held from another session made a `PUT` wait 5.04 s and answer 409 `identity_busy`, then
   201 once released.
5. **Links.** `Responsible` without `If-Match` 428; two people 200 `added` (one with a `homonymHint`), repeated
   `already_linked` with the same ETag; a person outside the scope 403 `entity_outside_scope`; an `itService` id 400
   `wrong_type`; six ids 400; a sixth responsible 409 `limit_exceeded`; `DELETE` `removed`/`not_linked`; a person's record
   403 `entity_protected`; `itService` 400 `links_not_supported`. `Applications` on the `itService`: `added`,
   `already_linked`, a unit 400 `wrong_type`, an application outside the scope 403, on an application 400
   `links_not_supported`.
6. **Batch of 200.** 100 `put-entity` + 100 `put-host`: 200 × 201 in 1.47 s (entities 14 → 114, hosts 4 → 104, entity
   property rows 33 → 333, taggees 2 → 102, audit rows 69 → 569). Replayed without `ifMatch`: 200 × 428, every `etag` the
   created one, 0.6 s. Replayed with them: 200 × 200, same 200 ETags, 0.73 s, row counts unchanged. 201 items: 400
   `batch_too_large`, nothing written; over 2 MiB 413; `text/plain` 415; an unknown op 400 naming `items[0]`. A mixed
   batch answered 201, 428, 412, 403, 400 `unknown_field`, 409 `host_exists` and 404 item by item.
7. **429.** The 3-a-minute token: three `Whoami` 200, the fourth 429 with `Retry-After: 60` and `rate_limited`; the other
   token was unaffected. Three batches of 200 were each 200 × 200 and the fourth request 429 (a batch is one permit).
8. **Network list.** From 127.0.0.1 a token restricted to 198.51.100.7/32: 401 with an empty body and no
   `WWW-Authenticate`, also with forged `X-Forwarded-For`, `X-Real-IP` and `Forwarded`; `last_used_at` stayed empty; one
   Warning naming the key id and address for three refusals. Widened by the administrator (200, canonical list), the token
   answered 200 and `Whoami` showed the list; a range with host bits set was 400 `invalid_parameter`; an IPv6-only list
   401 again. The governance trail recorded the old and new lists.
9. **Outside the binding.** `GET` of a sibling organisation's entity, a missing id and a `PATCH` of one: 404
   `not_found`; a `PUT` of a pair held outside the scope 404; a create under an out-of-scope or missing parent, or with no
   parent, 403; a host naming an out-of-scope `entityId` or `entityIds` 403; the filter for an out-of-scope pair an empty
   page. Nothing was written.
10. **Filters.** `?tag=tier.1` and `?tag=tier.1&tag=no-front-in-cmdb` found the application, adding a third tag nothing;
    `Tier.1` and six tags 400; `externalProvider` + `externalId` found it exactly, a different case nothing, one parameter
    alone 400; the host filter likewise.
11. **Audit actor.** 532 `audit_logs` rows carried `svc-cmdb-sync via api token <keyId>` (entity, property, host and link
    rows); the administrator's rows carried the administrator's login alone.

Also seen: eight concurrent `PUT`s of one new host pair → 1 × 201 and 7 × 428, one host; eight concurrent `PATCH`es adding
one new tag to eight entities → 8 × 200, one tag row; the tag cap set to 3 → 409 `tag_quota_exceeded`, an existing tag
still accepted; a token without `entities:links` 403 on `Responsible`, `Batch`, `Hosts` and `/Entities` (it lacked the
host scopes too); issuing a token for more than 180 days 400 `invalid_parameter`.

**Defect found and fixed (TDD).** Twenty concurrent `PUT …/by-external` of one new entity pair answered 1 × 201,
13 × 428, **5 × 404** and **1 × 409 without `id`**: a loser looked the holder up through the entity tree cached before the
winner's commit invalidated it. A create that loses the race now looks the holder up again and, when the cached scope
does not reach it, re-reads the scope from a tree loaded from the database (`IDalService.GetCurrentEntityScopeUncached`).
After the fix, five rounds of 20 gave 1 × 201 and 19 × 428 each, and the create-only form 1 × 201 and 19 × 409 naming the
entity; one entity per pair. Regression tests, seen failing first: `SystemicEntityUpsertRaceTest` (API.Tests, 4 cases, 3
failing before) and `EntityScopeUncachedTest` (API.Tests, 3).

**Registered, not fixed.** T698 — `POST /Entities` (the legacy route) answers 500 instead of 400 when a required property
is missing (older than M110). T699 — with several API instances, a systemic write naming an entity created on another
instance in the last 30 s (as parent, link target or primary) answers 403 or 404 until the cached tree expires; the
upsert is not affected. Observations that are not defects: the API logs TLS/HTTP2 tear-down errors when many concurrent
clients disconnect; a confinement refusal inside one batch logs 16 times (T673); `Retry-After` counts the seconds left in
the window.

## What the collector changes in its map

The collector's approved mapping names its rules M1–M10; each stays off until NetRisk delivers its gap and the gate,
where there is one, is passed. The rule ids are the collector's; this table says what NetRisk now accepts for each, so
the integrator can set `habilitado: true` rule by rule.

| Gap | Delivered by | Rule(s) in the collector's map | Change in the map |
|---|---|---|---|
| N4 external identity | T681, T682 | M5 | `habilitado: true`; key every object by `ExampleCmdb` + its register id on `PUT …/by-external/…`; keep each answered ETag for the next run (428 carries it); a `host_exists` or `already_exists` goes to a person, then the bind-once `PATCH` |
| N1 creatable types | T683 | M1, M8 | `habilitado: true`; units and sub-units before IT services, each `parentId` taken from the earlier answer; an IT service arrives `ownerPending` |
| N2 token-writable properties | T684 | M3, M4 | `habilitado: true`; `environment` ≤ 64 and `active` as a JSON boolean |
| N5 application descriptive fields | T692 | M6 | `habilitado: true`; `url`/`repository` `http`/`https` only, `version`/`origin`/`cloud` one line ≤ 64, `description` ≤ 4000, `usesAI` a JSON boolean |
| N3 responsible and application links | T685–T687 | M7, M8 (link part) | **Stays `habilitado: false` until the DPO decides**; then the token gains `entities:links` and the rules send ids, never names |
| N13 host with several applications | T688 | M9 | `habilitado: true`; send `entityIds` (1–20 applications, primary first) beside `entityId` |
| N6 host fields and batch | T690, T691 | M10, plus `lote_maximo: 200` | `habilitado: true`; `environment`/`owner` one line (≤ 64 / ≤ 255; `owner` is a DPO item); group writes into batches of at most 200 items |
| N12 tags | T689 | `etiqueta` | Set to the integrator's label (lower case, `^[a-z0-9][a-z0-9._-]{0,63}$`, e.g. `no-front-in-cmdb`); at most 10 per entity, the whole set is replaced on each write |
| N8 network list, N10 rate limit | T596, T586 | token settings, not map rules | Issue the token with the collector's egress address in `allowedNetworks` and a raised `rateLimitPerMinute`, as [api-tokens.md §10](../product-guides/api-tokens.md#10-a-token-for-a-register-synchronisation) says |
