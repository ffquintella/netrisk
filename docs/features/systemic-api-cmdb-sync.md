# Systemic API for a CMDB synchronisation: external identity, token-writable properties, links, tags and batch

- Status: **approved 2026-12-22; in delivery** — T681, T682 and T683 shipped in 2.95.0 and 2.96.0, T684 onward pending. Spec S82, milestone M110
  (Track 4). Extends S77 ([systemic-api-entities-hosts.md](systemic-api-entities-hosts.md)); everything S77 decides
  (scopes, confinement, ETag, 404/403 rules, strict bodies, no deletion) stays as written.
- Scope: `Model` (systemic DTOs, scope catalogue), `DAL` (entity external identity, numbered SQL 140),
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
| Token network allow-list | **T596** (open, Backlog) | **N8 is T596**; no new task, scheduled by this milestone |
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
classification; **no creation or edit of `person`** (D2); no certificate, database/schema, load-balancer service,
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

**Delivered (T683).** Q2 was approved as recommended. Where the delivery differs from or adds to the text above:

- 2.11 also declares `tokenCreatable` on the three types a token already created (`application`, `applicationModule`,
  `organizationData`), so the code rule "every required property is token-writable" and the hard-coded exclusion list are
  gone; `creatable` in `Types` is the configuration's, never below a floor of `person`, `organization` and
  `securityClassificationLevel`.
- The loader refuses `tokenCreatable` on those three (and any protected type), on a type with a required property a token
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

## D5 — A host with several applications (N13)

**Chosen:** keep `hosts.entity_id` as the **primary** link and use `host_application_links` for the rest; no new table.
The systemic DTOs gain `entityIds` (primary first, then the others, **only entities inside the token's scope**), the
`POST`/`PATCH`/`PUT by-external` bodies accept `entityIds` (1–20, all in scope, each an `application`), and the invariant
`entityId ∈ entityIds` holds (omitting `entityId` keeps the current one, or takes the first on create). Links the token
writes are stamped `source = systemic-api` (new constant, rank 1, equal to `cmdb`, so a person's `manual` link is never
overwritten, and the stale importer's rows are replaced only by the same rank). A token removes only links to entities it
can see; links outside its scope are kept and stay invisible to it.

**Visibility is not widened in this spec.** The DAL query filter and token scope still follow `hosts.entity_id` (the
primary). Making a host visible to everyone whose scope reaches *any* linked application would reveal, to scoped people
and tokens today, hosts that the Jira import already linked — a security-relevant change that needs the security team's
decision (Q3, recommendation: yes, in a later change with a census of affected hosts). Effects checked in code during T688:
risk by host and the full-mode linkage chain already read `host_application_links` (T284/T291), so they need no change;
the Hosts screen shows the extra links read-only; tests assert that finding counts and risk values are identical before
and after.

**Migration.** No schema change expected (verify the table's unique index on `(host_id, entity_id)` and its source
column in T688). Existing clients keep `entityId` working; the new field is additive. No data is moved or lost.

## D6 — Tags on entities (N12)

Reuse `tags` + `tags_taggees` (`Type` = the entity taggee type; if none exists, the task adds one constant, no schema
change). The systemic body field is `tags`: at most 10, each matching `^[a-z0-9][a-z0-9._-]{0,63}$` (lower case, one line,
≤ 64), a **replace-the-set** field on `POST`, `PATCH` and `PUT by-external`; part of the ETag; returned in summary and
detail. Filter: `GET /Entities?tag=a&tag=b` (up to 5, AND). A token creates tag rows with the same pattern and a global
cap (setting `systemic_api_max_new_tags_per_day`, default 100) so a bad run cannot fill the shared `tags` table; the first
intended tag is `no-front-in-cmdb`-style labels chosen by the integrator (the collector uses its own name).

## D7 — Host fields and batch (N6)

`environment` (≤ 64) and `owner` (≤ the column length, ≤ 255) join the host body, summary and ETag (columns exist). A
host written by a token keeps `source = systemic-api` for its own fields and never overwrites a field an import owns
(`criticality_source` precedence unchanged).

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

## D8 — Out of scope, with the recommendation asked for (N7, N9, N11)

N7: `active=false` (D3) and host `status=Retired` already retire; nothing more. N11: deletion stays forbidden.
**N9 recommendation:** do **not** model database schemas or change records now (high volume, no use in the risk index);
model certificates and application-to-application integrations only when a risk use case consumes them; load-balancer
virtual servers are a host service (`POST …/Services`) if ever needed. Product decision, not made here.

## D9 — Token network list and rate limit (N8, N10)

N8 is **T596** and is scheduled in M110 ahead of any production load. N10 is delivered by T586: the synchronisation
token is issued with `rateLimitPerMinute` raised (a `configuration` holder sets it; the batch keeps the initial load to
~15 batch calls). Neither adds code here.

## Database version 140 (described, not written)

Two-step ritual of the repository (EF migration, then numbered files; renumber if another change takes 140 first).
`Structure/140.sql`, no transaction, every statement guarded: `ALTER TABLE entities ADD COLUMN IF NOT EXISTS
external_provider varchar(32) NULL`, `… external_id varchar(128) NULL`, `CREATE UNIQUE INDEX IF NOT EXISTS
uq_entities_external_provider_external_id`, `CREATE INDEX IF NOT EXISTS idx_hosts_external_provider_external_id`.
`Data/140.sql`: `__EFMigrationsHistory` insert with `ON DUPLICATE KEY UPDATE`, the `db_version` bump last, settings
`INSERT IGNORE` for `systemic_api_max_new_tags_per_day`. `string` columns are `varchar`, never `char(n)`. The existing
schema-upgrade tests (idempotence, table references, retry, string column guard) cover it. N13, N12 and the rest need no
schema.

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

- **Security team (ESI):** the integration mechanism for this token (no network list until T596, no service-account
  user type), the new `entities:links` scope, the batch endpoint, the `provider_reserved` list, and Q3 (host visibility).
- **DPO:** creation or assignment of people from an external register. This spec delivers the `Responsible` endpoint but the
  integrator keeps it disabled until the DPO decides; no new personal data is returned by any route.
- **Product owner:** Q1–Q3 below.

## Open questions (each with a recommendation)

1. **Q1 — One scope or two for links.** Recommended: `entities:links` separate (D4). Alternative: reuse `entities:write`.
2. **Q2 — `itService` without a technical owner.** Recommended: allowed for tokens, flagged "owner pending" (D2).
   **Approved as recommended; delivered by T683.**
3. **Q3 — Host visibility through links.** Recommended: keep the primary-only rule now, widen later with a census (D5).
4. **Q4 — Upsert without `If-Match` on an existing record.** Recommended: 428 carrying the current etag (D1.5); the
   alternative (accept last-writer-wins) is rejected because it breaks S77's rule.

## Order of delivery

N4 (T681, T682), N1 (T683), N2 (T684), N3 (T685–T687), N13 (T688), N12 (T689), N6 (T690, T691), N5 (T692), N8 = T596,
N10 = none, documentation (T693), running-API observation (T694). Each increment builds and passes its tests before the
next; nothing is committed without the user's request.
