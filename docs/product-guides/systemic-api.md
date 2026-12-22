# Systemic API for entities and hosts

> For integrators: a CMDB, an asset inventory or a reporting system that reads and updates NetRisk
> entities and hosts without a person. Design: [S77](../features/systemic-api-entities-hosts.md), extended
> for a CMDB synchronisation by [S82](../features/systemic-api-cmdb-sync.md).
> Token administration for operators: [API tokens](api-tokens.md).

`/Systemic/v1` is a small, versioned contract. It returns DTOs built for it, never the internal
records, so it does not change when the desktop's screens do. The behaviour below is pinned by the
tests the S77 spec names. Its main paths (scope, confinement, paging, the ETag chain, 409, 428, 429)
were also observed against a running API on 2026-12-22 (T594).

## 1. The token

Every call carries `Authorization: Bearer nrk_<keyId>_<secret>`. Ask whoever administers NetRisk for
a token with the scopes below, bound to the entity your system manages if it manages one. Store the
secret the way your platform stores secrets. It is shown once and cannot be shown again.

| Scope | Reaches | The token also needs the permission |
|---|---|---|
| `entities:read` | `GET /Systemic/v1/Entities…` | `asset` |
| `entities:write` | `POST`, `PATCH`, `PUT /Systemic/v1/Entities…` | `asset` and `entities_manage` |
| `hosts:read` | `GET /Systemic/v1/Hosts…` | `hosts` |
| `hosts:write` | `POST`, `PATCH /Systemic/v1/Hosts…`, `POST …/Services` | `hosts` and `hosts_create` |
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
  "expiresAt": "2027-03-22T09:00:00", "rateLimitPerMinute": 120 }
```

`dormantPermissions` lists the permissions the token was given and its owner no longer holds. The
token loses them while they are dormant and gets them back when the owner does.

## 2. Reading

| Route | Filters | Sort |
|---|---|---|
| `GET /Systemic/v1/Entities` | `type`, `parentId`, `q` (the shown name contains), `status`, `updatedSince`, `externalProvider` with `externalId` (both, exact) | `id` (default), `name` (the shown name), `updatedAt` |
| `GET /Systemic/v1/Entities/{id}` | | |
| `GET /Systemic/v1/Entities/{id}/Children` | | |
| `GET /Systemic/v1/Entities/Types` | what each type exposes, accepts as a write and whether it can be created | |
| `GET /Systemic/v1/Hosts` | `q`, `ip`, `fqdn`, `entityId`, `includeDescendants`, `status`, `source`, `verifiedSince` | `id` (default), `hostName`, `lastVerificationDate` |
| `GET /Systemic/v1/Hosts/{id}` | | |

Paging is `page` (from 1) and `pageSize` (default 50, at most 200; a larger value is lowered to 200
without an error). A list answers the total in `X-Total-Count` and in the body:

```json
{ "items": [ { "id": 31, "hostName": "app01", "ip": "192.0.2.10", "fqdn": "app01.example.com",
  "os": "Linux", "macAddress": "00-00-5E-00-53-01", "status": 1, "source": "systemic-api",
  "entityId": 2, "registrationDate": "2026-12-22T13:05:41", "lastVerificationDate": null,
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
  (`personal`, `secret`, `undeclared`, `outOfScopeReference`);
- a host's free-form properties, never;
- a host's open-finding counts without `vulnerabilities:read` and the `vulnerabilities` permission:
  `openFindings` is `null` and `findingsWithheld` is `true`.

For an incremental sync, pass `updatedSince` (entities) or `verifiedSince` (hosts) set to the newest
timestamp of your previous pull. Use the value the API returned, not your own clock (see §5).

An entity carries `externalProvider` and `externalId` in its summary and detail: the identity your
register gave it (§3.1), both `null` when none did. The filter
`?externalProvider=ExampleCmdb&externalId=app-0001` matches exactly (case and every character count);
one parameter without the other is 400 `invalid_parameter`, and an entity outside your scope is an
empty page, like any other filter.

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
| `POST /Systemic/v1/Entities` | `type`, `parentId`, `name`, `description`, `objective`, `technology`, `externalProvider` with `externalId` | Only the types `Types` marks `creatable` (today `application`, `applicationModule`, `organizationData`); `name` up to 300 characters, the others up to 4000, each tightened by the type's own limit. 201 with the detail |
| `PATCH /Systemic/v1/Entities/{id}` | `name`, `description`, `objective`, `technology` | `If-Match` required. A `person` entity is 403 `entity_protected`. `externalProvider`/`externalId` may be sent only as they are (a no-op); any other value is 400 `identity_immutable` |
| `PUT /Systemic/v1/Entities/by-external/{provider}/{id}` | the `POST` fields | The upsert of §3.1 |
| `POST /Systemic/v1/Hosts` | `hostName` (required), `ip`, `fqdn`, `os`, `macAddress`, `comment`, `status`, `entityId` | `source` is set to `systemic-api`; the MAC is normalised to `00-00-5E-00-53-01` form; without `entityId` the host is filed under the token's only entity when it has exactly one. 201 with the detail |
| `PATCH /Systemic/v1/Hosts/{id}` | the same fields | `If-Match` required. Clearing `entityId` needs global scope |
| `POST /Systemic/v1/Hosts/{id}/Services` | `name`, `protocol` (lower-cased, up to 32), `port` (0 to 65535) | `If-Match` is the host's ETag; answers the service with the host's new ETag |

Bodies are read strictly: an unknown field is 400 `unknown_field` and nothing is written. Text over
its limit is refused, never cut. There are no deletes in v1.

### 3.1 Keeping entities in step with a register

Give each entity your register's identity and let NetRisk find it again: `externalProvider` names
your register (1 to 32 letters, digits, `.`, `_` or `-`) and `externalId` its id for the item (1 to
128 printable characters, no control characters, not beginning or ending with a space). Both are
sent together or not at all, are taken exactly as sent, and are set when the entity is created; they
do not change afterwards. One entity holds a pair. The providers NetRisk's own importers write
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
body can be sent on every run; another type or parent is 400 (a person moves an entity), and a parent
outside your scope is 403. An `If-Match` on a pair no entity holds is 412, and an `If-None-Match`
other than `*` is 400. A daily run is therefore: `PUT` without `If-Match`; on 201 keep the `ETag`; on
428 repeat with the `etag` it answered. The path segments are validated before anything is looked up
(400 `invalid_parameter`). An id holding `/` is sent with the `/` as is: a percent-encoded `%2F` is
read literally.

```bash
curl -s -X PUT "$NETRISK_URL/Systemic/v1/Entities/by-external/ExampleCmdb/app-0001" \
  -H "Authorization: Bearer $NETRISK_TOKEN" -H "Content-Type: application/json" \
  -d '{ "type": "application", "parentId": 2, "name": "Inventory", "technology": "Invented stack" }'
```

An entity that existed before your register's first run has no identity, and this API cannot give it
one: the first `PUT` creates a second entity. Ask a NetRisk administrator before the first run.

## 4. Errors

Every refusal the systemic API makes itself is `{ "error": "<code>", "message": "<sentence>" }`, with
`etag` or `id` added where the table says so.

| Status | `error` | Meaning |
|---|---|---|
| 400 | `invalid_parameter` | A query parameter is malformed, over 100 characters, or an unknown `sort` |
| 400 | `invalid_body`, `invalid_field`, `unknown_field` | The body is not an object, names a field twice or changes nothing; a field is malformed or over its limit; a field the route does not take |
| 400 | `type_not_creatable`, `parent_not_found`, `type_not_allowed_here` | Entity create rules (`Types` says which apply) |
| 400 | `provider_reserved`, `identity_immutable` | The provider is one NetRisk's importers write; an entity's identity does not change |
| 400 | `multi_valued`, `value_withheld` | The field holds several values, or its current value is withheld; a person resolves it in the desktop |
| 403 | `entity_outside_scope` | A create or move to an entity outside the token's scope, decided before the entity's existence is read |
| 403 | `entity_protected` | A `person` entity is edited only by a person |
| 403 | `insufficient_scope` | The token lacks the route's scope; the body lists `required` and `granted` |
| 404 | `not_found` | Missing, or outside the scope: the same answer |
| 409 | `host_exists` | A host in your scope already has this IP or FQDN; the message names its id. One outside the scope is not reported |
| 409 | `service_exists`, `type_not_configured` | Duplicate service; the entity's type left the configuration |
| 409 | `already_exists` | Another entity holds this external identity; `id` names it when it is in your scope |
| 412 | `precondition_failed` | Stale `If-Match`; the current ETag is in the `ETag` header and the body's `etag` |
| 428 | `precondition_required` | `If-Match` missing or `*`; on an upsert that found the entity, the body's `etag` is the current one |
| 429 | `rate_limited` | Over the token's own limit; wait `Retry-After` seconds |

Two refusals come from the authentication layer and have **an empty body**: **401** (the token is
unknown, expired, revoked, its owner disabled, or its bound entity deleted or outside its owner's
scope; no `WWW-Authenticate` header is sent) and **403** (the token's permissions or confinement do
not allow the route). Whoami shows what a usable token can do; why a token gets 401 is in its record,
which its owner or an administrator reads (the token's state: expired, revoked, owner disabled,
entity deleted).

## 5. Things to know

- **Rate limit.** Each token has its own budget per minute (default 120). It is counted per API
  process, so behind several API instances the effective budget is a multiple of it.
- **Timestamps carry no zone marker.** A host's dates are UTC. An entity's `createdAt` is the API
  host's local time and its `updatedAt` is the database server's time, which can differ (a known
  non-conformity with the UTC rule, S77 change document). Compare `updatedSince` with values the API
  returned, never with your own clock.
- **Two writers racing.** `If-Match` protects sequential writes. Two writes that pass the check at
  the same moment are not serialised; the second one wins.
- **Rotation.** When your token is rotated, the old one keeps working for the overlap the operator
  configured (default 24 hours). Swap the secret within it. See [API tokens](api-tokens.md#4-rotation-and-revocation).
