# Systemic API for entities and hosts

> For integrators: a CMDB, an asset inventory or a reporting system that reads and updates NetRisk
> entities and hosts without a person. Design: [S77](../features/systemic-api-entities-hosts.md), extended
> for a CMDB synchronisation by [S82](../features/systemic-api-cmdb-sync.md).
> Token administration for operators: [API tokens](api-tokens.md).

`/Systemic/v1` is a small, versioned contract. It returns DTOs built for it, never the internal
records, so it does not change when the desktop's screens do. The behaviour below is pinned by the
tests the S77 and S82 specs name. Its main paths (scope, confinement, paging, the ETag chain, 409, 428,
429) were observed against a running API on 2026-12-22 (T594), and so was everything a register
synchronisation uses — the upserts, units and IT services, application properties, links, tags, host
fields, batches of 200, allowed networks and the audit actor (T694, also 2026-12-22, invented data).

Reading order for a register synchronisation: the token (§1), the upserts (§3.1, §3.2), what a token
creates and writes (§3.3, §3.4), the recipe (§4), the errors (§5) and the limits (§6) — and §8, what
such an integration must not expect.

## 1. The token

Every call carries `Authorization: Bearer nrk_<keyId>_<secret>`. Ask whoever administers NetRisk for
a token with the scopes below, bound to the entity your system manages if it manages one. Store the
secret the way your platform stores secrets. It is shown once and cannot be shown again.

| Scope | Reaches | The token also needs the permission |
|---|---|---|
| `entities:read` | `GET /Systemic/v1/Entities…` | `asset` |
| `entities:write` | `POST`, `PATCH`, `PUT /Systemic/v1/Entities…` | `asset` and `entities_manage` |
| `entities:links` | `POST`, `DELETE /Systemic/v1/Entities/{id}/Responsible` and `…/Applications` (§3.5), and nothing else | `asset` and `entities_manage` |
| `entities:move` | with `entities:write`, a `parentId` other than the stored one on `PATCH` or `PUT` (§3.10); alone it reaches no write route, and it is issued only together with `entities:write` | `asset` and `entities_manage` |
| `hosts:read` | `GET /Systemic/v1/Hosts…` | `hosts` |
| `hosts:write` | `POST`, `PATCH`, `PUT /Systemic/v1/Hosts…`, `POST …/Services` | `hosts` and `hosts_create` |
| `vulnerabilities:read` | adds the open-finding counts to a host's detail | `vulnerabilities` |

A token holds at most the permissions it was given. It is **confined**: it reaches only the actions
that declare one of its scopes, so a `hosts:read` token is refused (403, empty body) on `/Hosts`,
`/Entities` and every other non-systemic route. It sees only the entities in its scope: its owner's
entities, or the one entity it is bound to and that entity's descendants.

`GET /Systemic/v1/Whoami` (any systemic scope) tells you what the token can do right now:

```json
{ "tokenId": 12, "keyId": "0f1e2d3c4b5a6978", "name": "inventory-sync", "ownerLogin": "svc-inventory",
  "scopes": ["hosts:read", "hosts:write"], "effectivePermissions": ["hosts", "hosts_create"],
  "dormantPermissions": [], "boundEntityId": 2, "global": false, "kind": "delegated",
  "expiresAt": "2027-03-22T09:00:00", "rateLimitPerMinute": 120, "allowedNetworks": ["198.51.100.7/32"] }
```

A token that may move entities (§3.10) has `entities:move` in `scopes`.

`dormantPermissions` lists the permissions the token was given and its owner no longer holds. The
token loses them while they are dormant and gets them back when the owner does.

`allowedNetworks` lists the client networks the token is accepted from; `[]` means from anywhere. Ask
for a list naming your system's egress addresses when the token is issued: a token restricted this way
is refused from every other address, so a stolen secret is useless outside your network. The address
checked is the one NetRisk sees on the connection; an `X-Forwarded-For` header you send is ignored.
If your egress address changes, the token starts answering 401, so tell the operator first. The
operator procedure is in [API tokens §9](api-tokens.md#9-allowed-client-networks).

## 2. Reading

| Route | Filters | Sort |
|---|---|---|
| `GET /Systemic/v1/Entities` | `type`, `parentId`, `q` (the shown name contains), `status`, `updatedSince`, `externalProvider` with `externalId` (both, exact), `tag` (up to 5, all must be carried, §3.7) | `id` (default), `name` (the shown name), `updatedAt` |
| `GET /Systemic/v1/Entities/{id}` | | |
| `GET /Systemic/v1/Entities/{id}/Children` | | |
| `GET /Systemic/v1/Entities/Types` | what each type exposes, accepts as a write (with each property's type and limit, §3.4), whether it can be created (`creatable`) and whether a token can move it (`movable`, §3.10) | |
| `GET /Systemic/v1/Hosts` | `q`, `ip`, `fqdn`, `entityId`, `includeDescendants`, `status`, `source`, `verifiedSince`, `externalProvider` with `externalId` (both, exact) | `id` (default), `hostName`, `lastVerificationDate` |
| `GET /Systemic/v1/Hosts/{id}` | | |

Paging is `page` (from 1) and `pageSize` (default 50, at most 200; a larger value is lowered to 200
without an error). A list answers the total in `X-Total-Count` and in the body:

```json
{ "items": [ { "id": 31, "hostName": "app01", "ip": "192.0.2.10", "fqdn": "app01.example.com",
  "os": "Linux", "macAddress": "00-00-5E-00-53-01", "status": 1, "source": "systemic-api",
  "environment": "Production", "owner": "Team A", "entityId": 2, "entityIds": [2, 5],
  "externalProvider": "ExampleCmdb", "externalId": "srv-0001",
  "registrationDate": "2026-12-22T13:05:41", "lastVerificationDate": null,
  "etag": "\"Q2x…\"" } ], "total": 1, "page": 1, "pageSize": 50, "hasMore": false }
```

What you will not see:

- an entity or host outside the token's scope: it is **404, as if it did not exist**, on a read and on
  a write;
- a parent outside the scope: `parentId` is `null`, the same as for a root entity, and listing with
  `parentId` naming it answers an empty page, as for a parent that does not exist;
- a name the property policy withholds: `name` is `null`, `q` never matches it, and `sort=name` places
  the entity with those that have no name (first, by id);
- the properties of a `person` entity, a value the property policy screens (credential-like keys and
  values) and keys the policy does not declare. The detail counts what it withheld in `withheld`
  (`personal`, `secret`, `undeclared`, `outOfScopeReference`), and says in `ownerPending` whether the
  type requires a person (an IT service's technical owner) that the entity does not hold yet (§3.3);
- a host's free-form properties, never;
- a host's link to an entity outside the token's scope: `entityIds` leaves it out, and the host's ETag
  does not cover it (§3.6);
- a host's open-finding counts without `vulnerabilities:read` and the `vulnerabilities` permission:
  `openFindings` is `null` and `findingsWithheld` is `true`.

For an incremental sync, pass `updatedSince` (entities) or `verifiedSince` (hosts) set to the newest
timestamp of your previous pull. Use the value the API returned, not your own clock (see §5).

An entity carries `externalProvider` and `externalId` in its summary and detail: the identity your
register gave it (§3.1), both `null` when none did. The filter
`?externalProvider=ExampleCmdb&externalId=app-0001` matches exactly (case and every character count);
one parameter without the other is 400 `invalid_parameter`, and an entity outside your scope is an
empty page, like any other filter.

A host carries the same two fields: the identity on its own record, which your register gave it
(§3.2) or one of NetRisk's importers wrote (`JiraAssets`, a scanner), both `null` when it has none.
The same filter on `/Hosts` matches exactly, and also finds a host by an identity a scanner recorded
for it, which its own fields do not show.

An entity carries `tags` in its summary and detail, sorted, `[]` when it has none (§3.7). A host
carries `environment` and `owner`, `null` when unset (§3.8).

## 3. Writing

Every write is checked against the ETag of the version you last read. Read first, then send the
`etag` back as `If-Match`:

```bash
curl -s "$NETRISK_URL/Systemic/v1/Hosts/31" -H "Authorization: Bearer $NETRISK_TOKEN" -D headers.txt
curl -s -X PATCH "$NETRISK_URL/Systemic/v1/Hosts/31" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" \
  -H "Content-Type: application/json" -d '{ "os": "Linux", "comment": "Rebuilt" }'
```

Each write answers the new ETag in the `ETag` header (and in the body's `etag`, except for a new
service, whose header carries the host's new ETag), so a chain of writes needs no read in between. No `If-Match`, or `If-Match: *`, is 428 `precondition_required`. A stale one is 412
`precondition_failed`, which carries the current ETag; read again, merge, and retry.

| Write | Body fields | Notes |
|---|---|---|
| `POST /Systemic/v1/Entities` | `type`, `parentId`, the type's writable properties (§3.4: `name`, `description`, `objective`, `technology`, and an application's `environment`, `active`, `url`, `repository`, `version`, `origin`, `cloud` and `usesAI`), `tags` (§3.7), `externalProvider` with `externalId` | Only the types `Types` marks `creatable` (today `application`, `applicationModule`, `organizationData`, `organizationUnit`, `subOrganizationUnit`, `itService`, `person`, `organization`, `securityClassificationLevel`), under a parent whose type allows them (§3.3); each property within the type and limit `Types` reports. 201 with the detail |
| `PATCH /Systemic/v1/Entities/{id}` | the type's writable properties (§3.4), `tags` (§3.7), `parentId` (§3.10) | `If-Match` required. `externalProvider`/`externalId` bind a pair once, to an entity that has none (§3.1); afterwards only the same pair (a no-op) is accepted, any other is 400 `identity_immutable`. Another `parentId` moves the entity and needs `entities:move` (§3.10); `type` is not a field here (400 `unknown_field`) |
| `PUT /Systemic/v1/Entities/by-external/{provider}/{id}` | the `POST` fields | The upsert of §3.1; on an update another `parentId` moves the entity, as `PATCH` does (§3.10) |
| `POST /Systemic/v1/Hosts` | `hostName` (required), `ip`, `fqdn`, `os`, `macAddress`, `comment`, `status`, `environment` and `owner` (§3.8), `entityId`, `entityIds` (§3.6), `externalProvider` with `externalId` | `source` is set to `systemic-api`; the MAC is normalised to `00-00-5E-00-53-01` form; without `entityId` the host is filed under the token's only entity when it has exactly one. A host in your scope with the same MAC, FQDN, host name (when one host has it) or IP is 409 `host_exists` (§3.2). 201 with the detail |
| `PATCH /Systemic/v1/Hosts/{id}` | the same fields | `If-Match` required. Clearing `entityId` needs global scope. `externalProvider`/`externalId` bind a pair once, to a host that has none (§3.2); afterwards only the same pair (a no-op) is accepted, any other is 400 `identity_immutable` |
| `PUT /Systemic/v1/Hosts/by-external/{provider}/{id}` | the `POST` fields | The upsert of §3.2 |
| `POST /Systemic/v1/Hosts/{id}/Services` | `name`, `protocol` (lower-cased, up to 32), `port` (0 to 65535) | `If-Match` is the host's ETag; answers the service with the host's new ETag |

Bodies are read strictly: an unknown field is 400 `unknown_field` and nothing is written. Text over
its limit is refused, never cut. There are no deletes in v1.

### 3.1 Keeping entities in step with a register

Give each entity your register's identity and let NetRisk find it again: `externalProvider` names
your register (1 to 32 letters, digits, `.`, `_` or `-`) and `externalId` its id for the item (1 to
128 printable characters, no control characters, not beginning or ending with a space). Both are
sent together or not at all, are taken exactly as sent, and are set when the entity is created or
bound once afterwards (below); they do not change after that. One entity holds a pair. The providers NetRisk's own importers write
(`JiraAssets`, `TrendMicroVisionOne`, `SecurityScorecard`, `TenableVulnerabilityManagement`, in any
case) are refused as 400 `provider_reserved`.

`PUT /Systemic/v1/Entities/by-external/{provider}/{id}` with the `POST` body creates or updates:

| The pair | Answer |
|---|---|
| held by no entity | creates it with the body, as `POST` would: **201**, the detail, `ETag`, `Location` |
| held by an entity in your scope, no `If-Match` (or `*`) | **428**; the body's `etag` (and the `ETag` header) is the current one: send it as `If-Match` |
| held by an entity in your scope, `If-Match` current | updates it with the `PATCH` fields: **200**. When nothing changes the ETag is the same and nothing is written |
| held by an entity in your scope, `If-Match` stale | **412** with the current `etag` |
| held by an entity outside your scope | **404**, as a read |
| any, with `If-None-Match: *` | create-only: a held pair is **409** `already_exists` with its `id` |

On an update, `type` and `parentId` may stay in the body when they say what is stored, so the same
body can be sent on every run and writes nothing. Another type is 400 `invalid_field`: a type never
changes. Another `parentId` moves the entity, under the rules of §3.10 (a token without `entities:move`
is 403 `insufficient_scope`), and a parent outside your scope is 403. An `If-Match` on a pair no entity holds is 412, and an `If-None-Match`
other than `*` is 400. A daily run is therefore: `PUT` without `If-Match`; on 201 keep the `ETag`; on
428 repeat with the `etag` it answered. The path segments are validated before anything is looked up
(400 `invalid_parameter`). An id holding `/` is sent with the `/` as is: a percent-encoded `%2F` is
read literally.

Two runs that upsert the same new pair at the same moment create one entity: one answers 201, the
others answer as a repeated call would — 428 with the current `etag`, or 409 `already_exists` naming
it for a create-only call (observed with 20 concurrent calls, T694).

```bash
curl -s -X PUT "$NETRISK_URL/Systemic/v1/Entities/by-external/ExampleCmdb/app-0001" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "Content-Type: application/json" \
  -d '{ "type": "application", "parentId": 2, "name": "Inventory", "technology": "Invented stack" }'
```

An entity that existed before your register's first run has no identity. Give it one once, before
the first `PUT` would create a second entity: `GET` the entity, then `PATCH /Systemic/v1/Entities/{id}`
with `If-Match` and `{ "externalProvider": …, "externalId": … }`. It answers 200 with a new `ETag`;
from then on the `PUT` finds the entity. A pair another entity holds is 409 `already_exists` (`id`
names it when it is in your scope), and a provider NetRisk's importers write is 400 `provider_reserved`.
Once an entity holds a pair, any other pair, or clearing it, is 400 `identity_immutable`, and sending
the same pair again is a no-op.

### 3.2 Keeping hosts in step with a register

Hosts take the same identity, with the same rules (§3.1), and
`PUT /Systemic/v1/Hosts/by-external/{provider}/{id}` answers exactly as the entity upsert's table
says — 201, 428 with the current `etag`, 200 with the same ETag when nothing changed, 412, 404 outside
your scope, `If-None-Match: *` for create-only. The pair is found on a host's own record or among the
identities a scanner recorded for it, in or out of your scope; it is written only on the host's own
record. Writes that name a pair are serialised per pair: if another request is writing the same pair
for more than 5 seconds the answer is 409 `identity_busy`, and repeating the request is safe.

Hosts differ from entities in two ways, because scanners and importers create hosts too:

- **No duplicate of a host you can see.** A create (`POST`, or a `PUT` that finds no host with the
  pair) first looks among the hosts in your scope for the same MAC address (any separators and
  case), then FQDN, then host name (only when exactly one host has it), then IP. A match is
  409 `host_exists` with the host's `id` and `matchedBy` (`macAddress`, `fqdn`, `hostName` or `ip`);
  nothing is created and nothing is taken over. A host outside your scope never matches. A host your
  register already knows by another id is another of its objects, so it never matches either.
- **Bind once.** A host that has no identity takes yours through `PATCH /Systemic/v1/Hosts/{id}` with
  `If-Match` and `{ "externalProvider": …, "externalId": … }`. From then on the `PUT` finds it. A pair
  another host holds is 409 `already_exists`.

A daily run is therefore: `PUT`; on 201 keep the `ETag`; on 428 repeat with the `etag` it answered;
on 409 `host_exists` read the host it names and, if it is yours, bind your pair to it once.

```bash
curl -s -X PUT "$NETRISK_URL/Systemic/v1/Hosts/by-external/ExampleCmdb/srv-0001" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "Content-Type: application/json" \
  -d '{ "hostName": "app01", "ip": "192.0.2.10", "macAddress": "00-00-5E-00-53-01", "entityId": 2 }'
```

A host that already carries an importer's identity (a scanner's or the Jira import's) cannot take
yours: its pair is not empty. Such a host answers your creates with 409 `host_exists` on every run
until a person decides which record it is.

### 3.3 Units, sub-units, IT services, people, organizations and classification levels

The entity configuration says which types a token creates (`tokenCreatable`, reported as `creatable`
by `GET /Systemic/v1/Entities/Types`) and where each may go: a new entity's parent must be of a type
whose `allowedChildren` lists it, and an entity without `parentId` must be of a type marked `isRoot`
(and needs a token with global scope). Otherwise the create is 400 `type_not_allowed_here`. Today:

| Type | Parent it goes under | What NetRisk fills |
|---|---|---|
| `organizationUnit` | an `organization` | `mainOrganization`, the parent's id |
| `subOrganizationUnit` | an `organizationUnit` or another `subOrganizationUnit` | `parentOrganizationUnit`, the parent's id |
| `itService` | an `organization`, `organizationUnit` or `subOrganizationUnit`, or none (a root) | `isActive` set to `True`; `technicalOwner` left empty |
| `person` | an `organization`, `organizationUnit`, `subOrganizationUnit` or `team`, or none (a root) | nothing |
| `organization` | none (always a root, so a token with global scope) | `isMainOrganization` set to `False` |
| `securityClassificationLevel` | an `organization` | `mainOrganization`, the parent's id |

The property that mirrors the parent is never sent: a body naming it (or `technicalOwner`, or any
other field the route does not list) is 400 `unknown_field`. An IT service needs a technical owner,
who is a person, and a token never sets a person: one you create has none, and its detail answers
`"ownerPending": true` until someone assigns the owner in NetRisk. `ownerPending` is computed, so it
is never sent either.

A person is created and edited like any other entity, by `PATCH`, by a repeated upsert (§3.1) or in a
batch, and `name` is the one property a token writes: `email`, `phoneNumber` and the other fields of the
record are 400 `unknown_field`, and people fill them in NetRisk. The answer, and every read, gives a
person's id and name and none of its properties. The name and the `externalId` are shown to every token
that reads the entity, so send an opaque key as `externalId`, never an e-mail address or a document
number.

A classification level needs both `name` and `description` (400 `invalid_field` without one).
Whether the level is `sensitive` is set by a person in NetRisk; until then a level you created reads as
not sensitive.

A type whose definition does not say `tokenCreatable: True` is 400 `type_not_creatable`. To stop tokens
creating one of the types above, remove the mark from it in `EntitiesConfiguration.yaml` and restart the API.

```bash
curl -s -X PUT "$NETRISK_URL/Systemic/v1/Entities/by-external/ExampleCmdb/ou-0001" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "Content-Type: application/json" \
  -d '{ "type": "organizationUnit", "parentId": 1, "name": "Finance" }'
```

### 3.4 What a token writes

The entity configuration also says which properties a token writes (`tokenWritable`), and
`GET /Systemic/v1/Entities/Types` reports them per type: `writableProperties` lists their keys and
`writablePropertyDetails` gives each one's `key`, `type`, `maxLength` and `singleLine` (one type,
abridged):

```json
{ "name": "application", "creatable": true,
  "writableProperties": [ "active", "cloud", "description", "environment", "name", "url", "usesAI" ],
  "writablePropertyDetails": [
    { "key": "active", "type": "boolean", "maxLength": null, "singleLine": false },
    { "key": "cloud", "type": "text", "maxLength": 64, "singleLine": true },
    { "key": "description", "type": "text", "maxLength": 4000, "singleLine": false },
    { "key": "environment", "type": "text", "maxLength": 64, "singleLine": false },
    { "key": "name", "type": "text", "maxLength": 250, "singleLine": false },
    { "key": "url", "type": "url", "maxLength": 2000, "singleLine": true },
    { "key": "usesAI", "type": "boolean", "maxLength": null, "singleLine": false } ] }
```

- **`text`** is a JSON string, trimmed, refused (never cut) over `maxLength`. On a `PATCH` an empty
  string clears a property the type does not require, and is refused for one it does (`name`). With
  `singleLine: true`, a line break or tab inside it is 400 `invalid_field`.
- **`url`** is `text` on one line that must also be an absolute `http` or `https` URL with no space
  and no user name or password (`https://user:secret@…` is refused). `javascript:`, `file:`, `data:`,
  `ftp:`, `mailto:` or a URL without a scheme is 400 `invalid_field`, and so is a URL carrying what
  reads like a credential (`?token=…`). The URL is stored as sent, not rewritten; `""` clears it.
- **`boolean`** is JSON `true` or `false`. Nothing else is converted: `"true"`, `1` or `null` is
  400 `invalid_field`. A read returns the value as stored, as text (`true`, `false`, or `True` for a
  flag the desktop set to its default); sending the value it already holds writes nothing.
- A property no type lets a token write — an application's `criticality`, `internetFacing`,
  `securityClassification` or `responsible`, an IT service's `technicalOwner` — is 400
  `unknown_field`. One another type writes but this type does not declare (an `environment` or a
  `url` on an `organizationUnit`) is 400 `invalid_field`.

Today: `name`, `description`, `objective` and `technology` on every type that has them (on a person,
only `name`); and on an application:

| Property | Type | Limit |
|---|---|---|
| `environment` | text | 64 |
| `active`, `usesAI` | boolean | — |
| `description` | text, line breaks allowed | 4000 |
| `url`, `repository` | url | 2000 |
| `version`, `origin`, `cloud` | text, one line | 64 |

Bodies written before these were added work unchanged and leave them as they are; each is covered by
the ETag, and an application that holds none of them keeps the ETag it had. A long URL whose path
holds a run of 32 or more letters, digits, `/`, `-` or `_` including a digit reads like a key and is
refused, as any such text is. A token never writes a reference to a person, a classification,
criticality or exposure property, or a credential-like or contact field: NetRisk refuses to start
with a configuration that says otherwise. The Entities screen shows the new properties; it does not
apply the URL or one-line rule to what a person types.

```bash
curl -s -X PATCH "$NETRISK_URL/Systemic/v1/Entities/4" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" \
  -H "Content-Type: application/json" \
  -d '{ "environment": "Production", "active": true, "url": "https://app.example.com/", "usesAI": false }'
```

### 3.5 Responsible people and linked applications

A token with `entities:links` adds and removes links by id. `entities:write` does not reach these
routes, and `entities:links` reaches nothing else: ask for both when your system needs both. Linking
people is a decision about personal data; check with whoever administers NetRisk before turning it on.

| Route | Takes | Notes |
|---|---|---|
| `POST /Systemic/v1/Entities/{id}/Responsible` | `{ "personIds": [ … ] }`, 1 to 5 ids | Existing people in your scope; an entity holds at most 5 (`limit_exceeded`), counting any you cannot see |
| `DELETE /Systemic/v1/Entities/{id}/Responsible?personId=…&personId=…` | 1 to 5 repeated values, no body | |
| `POST /Systemic/v1/Entities/{id}/Applications` | `{ "applicationIds": [ … ] }`, 1 to 20 ids | Only on a type with one application link (`businessProcess`, `itService`, `subProcess` today); any other is 400 `links_not_supported`. No total; an entity never names itself |
| `DELETE /Systemic/v1/Entities/{id}/Applications?applicationId=…` | 1 to 20 repeated values, no body | |

- `If-Match` is the entity's ETag (428 missing, 412 stale). The entity is 404 outside your scope,
  and 400 `links_not_supported` when its type has no such link. Every id must be in your scope (403
  `entity_outside_scope`, decided before it is read) and name a person or an application (400
  `wrong_type`). Removing the last value of a required property is 409 `required_property`.
- Both verbs are set operations: adding a link that exists, removing one that does not, or naming an id
  twice changes nothing. When nothing changes, nothing is written and the ETag stays the same.
- The answer is the entity's detail, as `GET` returns it with the same ETag, plus a `links` member
  that only these routes return: the property, and each id you named with its name and what happened.
  A person is shown by id and name only. `homonymHint` appears when another person you can see has
  the same name: it is the unit the person **you named** sits under, so you can check you chose the
  right one of the two.

```json
"links": { "property": "responsible", "items": [
  { "id": 31, "name": "Person A", "status": "added", "homonymHint": "Unit A" },
  { "id": 32, "name": "Person B", "status": "already_linked" } ] }
```

```bash
curl -s -X POST "$NETRISK_URL/Systemic/v1/Entities/4/Responsible" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" \
  -H "Content-Type: application/json" -d '{ "personIds": [31, 32] }'
curl -s -X DELETE "$NETRISK_URL/Systemic/v1/Entities/7/Applications?applicationId=40&applicationId=41" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG"
```

### 3.6 A host with several applications

A host belongs to one entity, `entityId` — the **primary** one, which decides who can see the host.
It can also run other applications. `entityIds` lists them all: the primary first, then the others in
ascending id order, **only those inside your scope**. A host without other links has
`"entityIds": [<entityId>]`.

`POST`, `PATCH` and `PUT /Systemic/v1/Hosts/by-external/…` accept `entityIds`, 1 to 20 ids (counted as
sent; an id given twice is kept once). It **replaces the set you can see**:

- Without `entityId`, a `POST` (or a `PUT` that creates) takes the first id as the primary; a `PATCH`
  keeps the current primary, and adds it to the set if you left it out. With `entityId`, the primary
  moves to it, and it is part of the set whether or not you listed it. `entityId: null` beside
  `entityIds` is 400 `invalid_field`.
- Every id must be in your scope (403 `entity_outside_scope`, decided before it is read). Every id other
  than the primary must name an `application` (400 `wrong_type`); the primary keeps `entityId`'s rule, so
  you can send back the set you read.
- A listed application without a link gets one, recorded as written by your register (`systemic-api`).
  A link you wrote yourself that the set leaves out is removed. A link a person set by hand or a NetRisk
  import wrote is never removed by a token (it stays in `entityIds`); a person's is never taken over either.
  A link a NetRisk import wrote and you list becomes your register's. A link to an entity outside your scope is never touched.
- Listing links again confirms them: they keep counting in the risk index as a register's links do, for
  30 days after the last confirmation by default. Nothing you can read changes, so the ETag does not.
- A body without `entityIds` leaves every link as it is: older clients keep working unchanged.

The host's ETag covers `entityIds` as you see it. A token with a narrower scope sees fewer ids, gets a
different ETag, and that ETag stays valid when a link outside its scope changes.

```bash
curl -s -X PUT "$NETRISK_URL/Systemic/v1/Hosts/by-external/ExampleCmdb/srv-0001" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" -H "Content-Type: application/json" \
  -d '{ "hostName": "app01", "entityIds": [2, 5, 9] }'
```

Links do **not** widen visibility: a host is visible to a token whose scope reaches its primary entity,
never through another link. Who sees a host through its other applications is an open decision.

### 3.7 Tags on entities

`POST`, `PATCH` and `PUT /Systemic/v1/Entities/by-external/…` accept `tags`, a list that **replaces
the entity's tags**:

- At most 10 names, counted as sent (a name given twice is then kept once). Each is 1 to 64 lower-case
  letters, digits, `.`, `_` or `-`, starting with a letter or a digit — `no-front-in-cmdb`, `tier.1`.
  Names are stored exactly as sent: `Prod` or `" prod"` is 400 `invalid_field`, not corrected.
- `[]` removes every tag; `null` is 400. A body without `tags` leaves them as they are, so older
  clients keep working unchanged.
- Sending the tags the entity already has changes nothing: same ETag, no audit row.
- Tags sent for a `person` are stored, but a person is answered by id and name only: it always reads
  `[]`, its ETag does not cover them and `?tag=` never finds it.

The ETag covers the tags. Read them back sorted from the summary and the detail, and find entities by
them with `GET /Systemic/v1/Entities?tag=pci&tag=tier.1` — up to 5 `tag` values, every one of which
the entity must carry, matched exactly. A malformed value, or a sixth one, is 400 `invalid_parameter`.

Tags are shared across NetRisk. A name nobody has used yet creates a tag, and the API creates at most
`systemic_api_max_new_tags_per_day` new tags (default 100) in any 24 hours, across every token. A
request that would pass that number is 409 `tag_quota_exceeded` and writes nothing: use existing tags
or repeat later. A name that differs from an existing tag only by accents is 409 `tag_conflict`;
choose another.

The cap is **soft**. Requests that run at the same time each check it before they write, so together they
can pass it by up to 10 tags per concurrent request. A tag a request created stays even when that
request then fails (for example an `If-Match` that went stale while it ran): such an orphan tag is not
removed, and it counts against the cap for the next 24 hours.

Two writes that add the same tag to the same entity at the same moment: one wins, and the other is
412 `precondition_failed` with the current ETag, as for a stale `If-Match`. Read the entity again and repeat.

```bash
curl -s -X PATCH "$NETRISK_URL/Systemic/v1/Entities/40" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" \
  -H "Content-Type: application/json" -d '{ "tags": ["no-front-in-cmdb", "tier.1"] }'
```

### 3.8 A host's environment and owner

`environment` (up to 64 characters) and `owner` (up to 255) are accepted on every host write and
shown on every host read. They follow the other optional text fields: trimmed, `""` clears the
field, `null` is 400. Each must be one line: a line break or tab is 400 `invalid_field`.

On a host that NetRisk's Jira Assets import holds (its `externalProvider` is `JiraAssets`), that
import writes both fields on every run, so a different value from you is 409
`field_owned_by_import` and nothing is written. Change it in the register that import reads. Sending
the value the host already has is accepted as no change.

`owner` is free text. Prefer a team or a role to a person's name: anyone who can read the host sees
it.

### 3.9 Many writes in one request

`POST /Systemic/v1/Batch` runs up to 200 entity and host writes in one request. Each item is one of
the single routes, with that route's body under `body` and its rules unchanged:

| `op` | Same as | Item fields |
|---|---|---|
| `put-entity` | `PUT /Systemic/v1/Entities/by-external/{provider}/{externalId}` | `provider`, `externalId`, `ifMatch`, `ifNoneMatch`, `body` |
| `patch-entity` | `PATCH /Systemic/v1/Entities/{id}` | `id`, `ifMatch`, `body` |
| `put-host` | `PUT /Systemic/v1/Hosts/by-external/{provider}/{externalId}` | `provider`, `externalId`, `ifMatch`, `ifNoneMatch`, `body` |
| `patch-host` | `PATCH /Systemic/v1/Hosts/{id}` | `id`, `ifMatch`, `body` |

`ifMatch` and `ifNoneMatch` are the headers' values as strings. Links, services, tags endpoints and
deletions are not batch items. The token needs both `entities:write` and `hosts:write`, and its owner
every permission the four routes need.

```bash
curl -s -X POST "$NETRISK_URL/Systemic/v1/Batch" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "Content-Type: application/json" \
  -d '{ "items": [
        { "op": "put-entity", "provider": "ExampleCmdb", "externalId": "app-0001",
          "body": { "type": "application", "parentId": 2, "name": "Customer portal" } },
        { "op": "put-host", "provider": "ExampleCmdb", "externalId": "srv-0001", "ifMatch": "\"3f2a…\"",
          "body": { "hostName": "app01", "ip": "192.0.2.10" } },
        { "op": "patch-host", "id": 7, "body": { "environment": "production" } } ] }'
```

```json
{ "results": [
    { "index": 0, "status": 201, "id": 41, "etag": "\"9c1d…\"", "body": { "summary": { "id": 41, … }, … } },
    { "index": 1, "status": 200, "id": 12, "etag": "\"3f2a…\"", "body": { "summary": { "id": 12, … }, … } },
    { "index": 2, "status": 428, "error": { "error": "precondition_required", "message": "…", "etag": "\"77b0…\"" } } ] }
```

- **The request is checked whole first.** No items, more than 200 (400 `batch_too_large`), an unknown
  `op` (400 `unknown_op`), an unknown or missing item field, a `body` that is not an object, or a
  request over 2 MiB (413 `batch_too_large`) runs nothing; the message names the item (`items[3]: …`).
- **Then items run one after the other, in the order sent.** A later item sees what an earlier one
  wrote, so send a unit before the applications under it. An item cannot refer to another item: take
  a new unit's `id` from its result and use it in the next batch.
- **There is no global rollback.** The answer is always 200 with one result per item, in order:
  `status` is what the single route would have answered; on success `id`, `etag` and `body` (that
  route's answer) are set, otherwise `error` (that route's refusal body). Repeating a batch is safe in the same way repeating each `PUT` is.
- **Per item:** 403 `scope_missing` when the token may not run that op, 408 `not_processed` for the
  items not started within 60 seconds or after the client gave up, 500 `internal_error` (no detail)
  when one item fails unexpectedly; the other items still run. Each write is audited as the token,
  as on the single route.
- **Rate limit.** A batch counts as one request; the 200-item cap is what bounds it.
- **Moves.** A `put-entity` or `patch-entity` item that changes `parentId` needs `entities:move` too,
  as its single route does (§3.10); without it that item is 403 `insufficient_scope` and the others run.

### 3.10 Moving an entity to another parent

From NetRisk 2.106.0 a token with **both** `entities:write` and `entities:move` corrects where an
entity sits: `PATCH /Systemic/v1/Entities/{id}` with `{ "parentId": <id> }`, or the daily `PUT` of
§3.1 naming another parent. Check for the feature before relying on it: `GET /Systemic/v1/Entities/Types`
answers `"movable": true` on each type a token may move (an older API sends no `movable` field), and
Whoami lists `entities:move` in `scopes` when your token holds it.

```bash
curl -s -X PATCH "$NETRISK_URL/Systemic/v1/Entities/41" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "If-Match: $ETAG" \
  -H "Content-Type: application/json" -d '{ "parentId": 3 }'
```

| Rule | Answer |
|---|---|
| `If-Match` missing or `*`; stale | 428 `precondition_required`; 412 `precondition_failed` with the current `etag` |
| The token holds `entities:write` but not `entities:move` | 403 `insufficient_scope`, nothing written (the message names the scope) |
| The entity is outside your scope | 404, as a read |
| The new parent is outside your scope — checked before whether it exists, so a hidden entity is never confirmed | 403 `entity_outside_scope` |
| The current parent is outside your scope (the entity sits under a subtree you do not hold) | 403 `entity_outside_scope` |
| `"parentId": null` (to the root), or leaving the root | Only a token with global scope, and only for a type marked `isRoot`; otherwise 403 `entity_outside_scope` or 400 `type_not_allowed_here`. `null` is compared with the parent you see: for an entity at the root, and for one whose parent is outside your scope (both read `parentId: null`, §2), sending it back is a no-op, so your bound unit's daily `PUT` writes nothing. Only for an entity whose parent you see does `null` ask for the root |
| The new parent does not exist (a global token) | 400 `parent_not_found` |
| The new parent's type does not list the entity's type in `allowedChildren` (the create's rule, §3.3) | 400 `type_not_allowed_here` |
| The new parent is the entity itself or one of its descendants | 400 `parent_cycle` |
| The entity's type is not one a token creates (`movable: false`) | 400 `type_not_movable` |
| `parentId` not a whole number from 1, or not a number | 400 `invalid_field` |
| The stored parent | A no-op: 200, the same ETag, nothing written, no audit line |

A move answers 200 with the detail and the new ETag (header and `etag`); `parentId` is part of the
ETag. It moves `updatedAt`, so `updatedSince` finds the entity, and it is audited as the token, with
the parent before and after. A move and other field changes in one body land together or not at all.

- **The subtree goes along.** Moving a unit moves everything under it: the descendants keep their own
  parent, so they are not rewritten and their ETags do not change.
- **The property that mirrors the parent follows.** For a type whose definition has one
  (`mainOrganization` of a unit and of a classification level, `parentOrganizationUnit` of a sub-unit,
  §3.3), the move writes the new parent's id into it, as the create filled it. It mirrors the direct
  parent only, so the descendants' own values stay right. A token still never sends that property.
- **An IT service without its technical owner** (`ownerPending: true`) moves like any other; the owner
  stays for a person to assign.
- **Visibility changes with the parent.** A token bound under the old parent stops seeing the entity
  and its subtree, and one bound under the new parent starts to. That is why the move needs its own
  scope and both parents inside yours.
- **An `organization` is `movable: true` but goes under no parent.** It is a type a token creates, so
  `Types` marks it movable, yet no type lists `organization` in `allowedChildren`: a move under any
  parent is 400 `type_not_allowed_here`, and it already stands at the root.
- **Send related moves one after another.** Two writes at the same moment are not serialised (§8): two
  `PATCH`es with the same ETag can both pass, and two moves crossing each other (A under B, B under A)
  can both pass the cycle check. Wait for each move's answer before sending one that involves the same
  entities.

## 4. A daily synchronisation, step by step

A register that keeps units, IT services, applications and hosts in NetRisk runs the same job every
day. Every write below is an upsert by your register's id, so the job is safe to run again, from the
start, after any failure.

**Before the first run.** Ask the operator for the token described in
[API tokens §10](api-tokens.md#10-a-token-for-a-register-synchronisation), then call
`GET /Systemic/v1/Whoami` and check `scopes`, `boundEntityId` (the root your units go under),
`expiresAt`, `rateLimitPerMinute` and `allowedNetworks`. Read `GET /Systemic/v1/Entities/Types` once
per run: it says which types you create and which properties, with which limits, you may send.

**Order.** Parents before children, because an item names its parent by NetRisk id and a batch has no
cross-item references (§3.9):

1. **Units and sub-units** — `put-entity` with `type` `organizationUnit` (parent: the bound root) or
   `subOrganizationUnit` (parent: a unit). Keep each answer's `id` and `etag` against your register's
   id.
2. **IT services** — `put-entity` with `type` `itService`, `parentId` the unit's NetRisk id. One you
   create answers `ownerPending: true` until a person in NetRisk assigns its technical owner (§3.3).
3. **Applications** — `put-entity` with `type` `application` under their unit, with the descriptive
   properties (§3.4) and `tags` (§3.7).
4. **Hosts** — `put-host` with `entityId` (the primary application or unit) and `entityIds` (every
   application the host runs, §3.6), plus `environment` and `owner` (§3.8).
5. **Links** (a token with `entities:links`, §3.5) — the applications of each IT service through
   `POST …/Applications`. Leave the responsible-people call off until whoever administers NetRisk
   says the data-protection decision allows it.

Send each layer in batches of up to 200 items (`POST /Systemic/v1/Batch`), and the next layer once the
previous one's results are in. A layer of 2,600 objects is 13 batches; observed on a local API with
invented data, a batch of 200 new entities and hosts took about 1.5 seconds and its replay under a
second (T694).

**Re-running.** On the first run every item answers 201. On the next run either:

- send each item without `ifMatch`: it answers 428 with the current `etag` in `error.etag`; send those
  items again with `ifMatch` set to it — 200, the same ETag and nothing written when nothing changed;
  or
- keep the ETags of the last run and send them as `ifMatch` at once — 200 when nobody changed the
  record since; 412 with the current `etag` when a person did.

Either way, an unchanged register writes nothing and leaves no audit row. Observed: 200 items created,
replayed without `ifMatch` (200 × 428, each carrying the ETag the create answered), replayed with it
(200 × 200, the same 200 ETags), and the entity, property, host, link, tag and audit row counts
unchanged by both replays (T694).

**What to do with each answer.**

| Answer | Meaning | What the job does |
|---|---|---|
| 201, 200 | Created; updated or unchanged | Store `id` and `etag` |
| 428 `precondition_required` | The record exists and you sent no `If-Match` | Send again once with the `etag` from the answer |
| 412 `precondition_failed` | Somebody changed the record since your ETag | Read it (or take the answer's `etag`), decide which fields your register owns, send again once; do not loop |
| 409 `host_exists` | A host in your scope has the same MAC, FQDN, host name or IP | `GET` the host `id` names; if it is your object, bind your pair to it once with `PATCH` and `If-Match` (§3.2), otherwise report it to a person |
| 409 `already_exists` | Another record holds the pair (on a bind or a create-only call) | Report it; the pair already identifies something |
| 409 `identity_busy` | Another request is writing the same pair | Wait a few seconds and send again; nothing was written |
| 409 `tag_quota_exceeded`, `tag_conflict` | The new-tag cap is reached; an accent variant exists | Send the item without the new tag, or another name; report it |
| 409 `field_owned_by_import` | A NetRisk import writes this host's environment or owner | Stop sending those fields for that host |
| 403 `entity_outside_scope` | The parent, primary entity or link target is outside the token's scope | Report it; never retry |
| 404 `not_found` | The record is outside your scope (or does not exist) | Report it; never retry |
| 429 `rate_limited` | Over the token's budget | Wait `Retry-After` seconds, then go on |
| 401 (empty body) | Token expired, revoked, outside its allowed networks, owner disabled | Stop the run and alert the operator; do not retry in a loop |
| 408 `not_processed` (batch item) | The batch's 60 seconds ran out before this item | Send the item in the next batch |
| 500 `internal_error` (batch item) | That item failed unexpectedly; the others ran | Send it again once later; report it if it fails again |

**Retiring.** Nothing is deleted (§8). When your register retires an application, send
`"active": false`; when it retires a host, send its `status` as 27 (Retired).

## 5. Errors

Every refusal the systemic API makes itself is `{ "error": "<code>", "message": "<sentence>" }`, with
`etag` or `id` added where the table says so.

| Status | `error` | Meaning |
|---|---|---|
| 400 | `invalid_parameter` | A query parameter is malformed, over 100 characters, or an unknown `sort` |
| 400 | `invalid_body`, `invalid_field`, `unknown_field` | The body is not an object, names a field twice or changes nothing; a field is malformed or over its limit; a field the route does not take |
| 400 | `type_not_creatable`, `parent_not_found`, `type_not_allowed_here` | Entity create and move rules: the type is not `creatable`, the parent does not exist, or the parent's type does not allow this type (or it is not a root type) — `Types` says which apply (§3.3, §3.10) |
| 400 | `type_not_movable`, `parent_cycle` | A move of a type a token does not create (`movable: false`); a move under the entity itself or one of its descendants — §3.10 |
| 400 | `provider_reserved`, `identity_immutable` | The provider is one NetRisk's importers write; an identity is bound once, to a host or entity that has none, and does not change afterwards |
| 400 | `multi_valued`, `value_withheld` | The field holds several values, or its current value is withheld; a person resolves it in the desktop |
| 400 | `links_not_supported`, `wrong_type` | The entity's type has no such link; an id names no person (or no application) — §3.5, §3.6 |
| 400 | `batch_too_large`, `unknown_op` | A batch of more than 200 items; an item whose `op` is not one of the four — §3.9, nothing runs |
| 403 | `entity_outside_scope` | A create, move or link (a host's `entityIds` included) to an entity outside the token's scope, decided before the entity's existence is read |
| 403 | `insufficient_scope` | The token lacks the route's scope; the body lists `required` and `granted`. A move by a token without `entities:move` gives the same code with only the `message` naming the scope (§3.10) |
| 403 | `scope_missing` | A batch item the token may not run; that item only — §3.9 |
| 404 | `not_found` | Missing, or outside the scope: the same answer |
| 408 | `not_processed` | A batch item not started within 60 seconds; nothing was written for it — §3.9 |
| 409 | `host_exists` | A host in your scope already has this MAC, FQDN, host name (when unique) or IP; `id` names it and `matchedBy` the field. One outside the scope is not reported |
| 409 | `service_exists`, `type_not_configured` | Duplicate service; the entity's type left the configuration |
| 409 | `already_exists` | Another entity or host holds this external identity (on a create or a bind); `id` names it when it is in your scope |
| 409 | `identity_busy` | Another request is writing the same external identity; repeat the request |
| 409 | `limit_exceeded`, `required_property` | The link would pass the property's total, or leave a required property empty — §3.5 |
| 409 | `tag_quota_exceeded`, `tag_conflict` | The request would create more new tags than NetRisk accepts in 24 hours; a new tag differs from an existing one only by accents — §3.7 |
| 409 | `field_owned_by_import` | The host's environment or owner is written by a NetRisk import; change it in that import's register — §3.8 |
| 412 | `precondition_failed` | Stale `If-Match`; the current ETag is in the `ETag` header and the body's `etag` |
| 428 | `precondition_required` | `If-Match` missing or `*`; on an upsert that found the entity, the body's `etag` is the current one |
| 413 | `batch_too_large` | A batch body over 2 MiB; nothing runs |
| 415 | `unsupported_media_type` | A batch sent without `Content-Type: application/json` |
| 429 | `rate_limited` | Over the token's own limit; wait `Retry-After` seconds |
| 500 | `internal_error` | A batch item failed unexpectedly; no detail is given, the other items still ran |

Two refusals come from the authentication layer and have **an empty body**: **401** (the token is
unknown, expired, revoked, its owner disabled, its bound entity deleted or outside its owner's
scope, or the request comes from outside the token's `allowedNetworks`; no `WWW-Authenticate` header
is sent) and **403** (the token's permissions or confinement do
not allow the route). Whoami shows what a usable token can do; why a token gets 401 is in its record,
which its owner or an administrator reads (the token's state: expired, revoked, owner disabled,
entity deleted).

## 6. Limits

| What | Limit | Over it |
|---|---|---|
| `pageSize` | 1 to 200 (default 50) | Lowered to 200 |
| A query parameter | 100 characters | 400 `invalid_parameter` |
| `externalProvider` | 1 to 32 letters, digits, `.`, `_`, `-` | 400 `invalid_field` / `invalid_parameter` |
| `externalId` | 1 to 128 printable characters, no space at either end | 400 `invalid_field` / `invalid_parameter` |
| An entity's text property | The `maxLength` `Types` reports: `name`, `objective`, `technology` 250; an application's `description` 4000 (others 250); `environment`, `version`, `origin`, `cloud` 64; `url`, `repository` 2000 | 400 `invalid_field`, never cut |
| Tags | 10 per entity, each 1 to 64 of `a-z`, `0-9`, `.`, `_`, `-`; 5 in a `tag` filter | 400 `invalid_field` / `invalid_parameter` |
| New tags, every token together | `systemic_api_max_new_tags_per_day` (default 100) in any 24 hours | 409 `tag_quota_exceeded` |
| Responsible people | 1 to 5 per call, 5 per entity | 400 `invalid_field`; 409 `limit_exceeded` |
| Linked applications | 1 to 20 per call | 400 `invalid_field` |
| A host's `entityIds` | 1 to 20 | 400 `invalid_field` |
| A host's `hostName`, `ip`, `fqdn`, `os`, `macAddress` | 255 characters | 400 `invalid_field` |
| A host's `comment` | 2000 characters | 400 `invalid_field` |
| A host's `environment`, `owner` | 64 and 255 characters, one line | 400 `invalid_field` |
| A service's `name`, `protocol`, `port` | 255, 32, 0 to 65535 | 400 `invalid_field` |
| A batch | 200 items, 2 MiB, 60 seconds | 400 / 413 `batch_too_large`; 408 per item |
| Requests per token | Its `rateLimitPerMinute` (default 120, an administrator sets up to 100000); a batch counts once | 429 `rate_limited` with `Retry-After` |
| Waiting for another writer of the same host identity | 5 seconds | 409 `identity_busy` |
| A token's life | The operator's ceiling, 180 days by default | 401 once expired |

## 7. Things to know

- **Rate limit.** Each token has its own budget per minute (default 120). It is counted per API
  process, so behind several API instances the effective budget is a multiple of it.
- **Several API instances.** Each instance keeps the entity tree it computes scopes from for up to
  30 seconds. An entity created through one instance can therefore read 404 — and be refused as a
  parent or link target with 403 — on another for up to 30 seconds. An upsert that finds it is not
  affected. Behind a load balancer, give a new layer that time, or repeat a 403/404 once after it.
- **Timestamps carry no zone marker.** A host's dates are UTC. An entity's `createdAt` is the API
  host's local time and its `updatedAt` is the database server's time, which can differ (a known
  non-conformity with the UTC rule, S77 change document). Compare `updatedSince` with values the API
  returned, never with your own clock.
- **Two writers racing.** `If-Match` protects sequential writes. Two writes that pass the check at
  the same moment are not serialised; the second one wins. Writes that name a host's external
  identity are the exception: they are serialised per pair, so two runs never create two hosts for
  one pair.
- **Rotation.** When your token is rotated, the old one keeps working for the overlap the operator
  configured (default 24 hours). Swap the secret within it. See [API tokens](api-tokens.md#4-rotation-and-revocation).

## 8. What a register integration must not expect

The systemic API keeps a register's view of applications, hosts and units in NetRisk. It is not a
general write path, and these are deliberate:

- **No deletion.** Nothing is deleted through `/Systemic/v1` — not an entity, a host, a link a person
  set or a tag row. Retire instead (§4): `active: false` on an application, `status` 27 on a host.
- **Of a person, the name only.** A token creates and edits a `person` by its `name` (§3.3), never sets a
  person reference (`technicalOwner`, `responsible` as a field) and names existing people only by id on
  the `Responsible` route — which stays off until the data-protection decision allows it. People come
  back as id and name, nothing else.
- **No risk-bearing fields.** Criticality, internet exposure and security classification are written
  by people in NetRisk, never by a token (400 `unknown_field`).
- **No retyping, and moves only inside your scope.** `type` is set at creation; a different value
  later is 400. `parentId` changes only for a token that also holds `entities:move`, with both parents
  in its scope and the create's placement rules (§3.10).
- **No take-over.** A host that matches yours is answered 409 `host_exists`, never adopted; a pair a
  NetRisk importer writes (`JiraAssets`, scanners, other reserved providers) is never yours; a field an
  import owns is not overwritten (409 `field_owned_by_import`).
- **No wider visibility through links.** A host is visible through its primary entity only; linking it
  to more applications does not show it to anyone new (an open decision).
- **No cross-item references and no rollback in a batch.** Each item stands alone; a failure leaves
  the items before it written.
- **No serialisation of two writers on one record**, except writes naming the same host identity:
  `If-Match` protects sequential writes, not simultaneous ones.
- **No secrets or contact data back.** A withheld property is left out (a withheld name reads `null`)
  and counted in `withheld`; no route returns it.
- **No tag catalogue**, and no modelling of database schemas, certificates, change records or
  application-to-application integrations in this version.
- **No notification back to the register.** NetRisk does not call your system; read with
  `updatedSince` and `verifiedSince` (§2).
