# API tokens: policy and operation

> For operators and administrators. What a token carries, the settings that govern it, rotation,
> confinement, how to move older tokens to enforcement safely, and how to restrict a token to the
> client networks it is used from (§9). Design: [S77](../features/systemic-api-entities-hosts.md).
> For integrators: [Systemic API](systemic-api.md) and [CI/CD integration](../ci/README.md).

A NetRisk API token (`nrk_<keyId>_<secret>`) lets another system call the API without a person. It is
stored as a SHA-256 hash and its secret is shown once, at issue or rotation. Nothing can show it again.

## 1. Who issues tokens

| Where | Who | What |
|---|---|---|
| Account window → API tokens; `/ApiTokens/mine` | A user holding `api_tokens_own` | Tokens that act as themselves, at most `api_tokens_max_active_per_user` usable ones, each with a unique name |
| Administration → API tokens; `/ApiTokens` | A holder of `configuration` (in practice the administrators: the key is not seeded) | Every token, including on behalf of another user, with an optional per-token rate limit |

A token can never issue, rotate or revoke tokens: both routes refuse every token. On behalf of another
user, the owner must be enabled and no more privileged than the issuer (403 `owner_more_privileged`
otherwise), and the owner gets an in-app notice whenever somebody else issues, rotates or revokes a
token acting as them.

The desktop screens were built in T592. They have not yet been observed in a running desktop
(T671); the API routes behind them were observed (T594).

## 2. What a token carries

Since database version 139 there are two kinds:

- **Delegated** (every token a person issues or rotates since version 139). It carries the
  permissions it was given (`api_token_permissions`) **intersected with what its owner holds now**.
  A permission the owner loses is dormant on the token until the owner gets it back. Global scope
  only when `global_scope` was delegated and both the issuer and the owner hold it. Always confined
  (§5).
- **Legacy** (every token issued before version 139, and the plugin-sync token). It carries every
  permission of its owner, as before. Confinement follows the setting (§5).

Neither kind carries a role claim, so no token passes an administrator-only route, whoever its owner
is. A token bound to an entity sees that entity and its descendants only. The binding must be inside
the owner's and the issuer's scope at issue (403 `entity_outside_scope`, the same answer for a missing
id), and inside the owner's scope at every request. If the bound entity is deleted, the token stops
working (401; state *Entity deleted*) instead of falling back to its owner's whole scope.

**An administrator's own token holds only the keys the administrator holds explicitly.** The admin
flag grants every permission to the person, but it is not a permission a token can be given, so
issuing `hosts:read` for an administrator who holds no `hosts` key is 403 `permission_not_delegable`.
Prefer a dedicated, minimally permitted user per integration over an administrator's token.

Issuance refusals: 400 `owner_unavailable`, `permission_not_used_by_scope`, `scope_needs_permission`,
`scope_not_issuable` (a scope not offered at issuance: `risks:read`, `plugins:sync`), `scope_needs_scope`
(`entities:move` asked for without `entities:write`, whose writes it widens), `global_scope_with_binding`
(`global_scope` delegated to a token bound to an entity), `invalid_parameter`; 403 `owner_more_privileged`, `entity_outside_scope`, `permission_not_delegable`;
409 `too_many_tokens`, `name_in_use`, `token_not_rotatable`, `system_token`. Each is
`{ "error", "message" }`. A bad `allowedNetworks` list (§9) is 400 `invalid_parameter` with
`parameterName` `allowedNetworks`, and nothing is issued.

## 3. Policy settings

Rows in the `settings` table, added by version 139. There is no screen or console command for them
yet. Change them with SQL on the API's database. Each API process reads them through a 60-second
cache, so a change takes effect within a minute without a restart.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| `api_tokens_default_lifetime_days` | 90 | 1–365 | Expiry when none is asked (never past the maximum) |
| `api_tokens_max_lifetime_days` | 180 | 1–365 | Ceiling for any token a person asks for; past it is 400 `invalid_parameter` on `expiresAt` |
| `api_tokens_rotation_overlap_hours` | 24 | 0–168 | How long the old token keeps working after a rotation; 0 revokes it at once |
| `api_tokens_default_rate_limit_per_minute` | 120 | 1–100000 | Budget of a token without its own value |
| `api_tokens_max_active_per_user` | 10 | 1–1000 | Usable tokens a user may hold through self-service |
| `api_tokens_scope_confinement` | `observe` | `observe`, `enforce` | Whether legacy tokens are confined (§5) |
| `systemic_api_max_new_tags_per_day` | 100 | 0–10000 | New tags the systemic API may create in any 24 hours, across every token; 0 lets tokens use existing tags only ([systemic API §3.7](systemic-api.md#37-tags-on-entities)) |

`systemic_api_max_new_tags_per_day` is added by version 141 and read on every request that would
create a tag, not through the cache. A value that is not a number falls back to the default; one out of range is clamped. The 180-day
ceiling matches the corporate security norm's six-month rotation for an integration credential: do
not raise it without the norm's exception record.

```sql
UPDATE settings SET value = '60' WHERE name = 'api_tokens_default_lifetime_days';
```

## 4. Rotation and revocation

Rotation issues a **new delegated token** with the same name, scopes, binding, rate limit and allowed
networks (§9) and the default lifetime, linked to the old one (`replacesTokenId` / `replacedBy`), and shows its secret once. The old token's expiry becomes
the earlier of its own and *now + overlap*. Both work during the overlap; after it the old one is
401 and listed as *Expired*. With an overlap of 0 the old token is revoked as *Rotated* at once.

A token is not rotated when it is revoked, already rotated, or has lost its binding (409
`token_not_rotatable`) — including when another rotation or a revocation of it saves first while it is being
rotated: a token has at most one successor, and a revocation is never overwritten — or when it is the plugin-sync token (409 `system_token`: the API provisions
and replaces it; revoke it to force a replacement).
Rotation re-checks every issuance rule, so a key the owner lost makes it 403.

**Rotating a legacy token makes it delegated**, with only the keys its scopes require, and therefore
confined. Rotate a legacy token only once you know it uses only routes that declare its scopes (§5).

Revocation takes effect on the next request (401). An owner may revoke a token somebody else issued
on their behalf.

## 5. Confinement, and moving legacy tokens to `enforce`

A confined token reaches only the actions that declare one of its scopes. Everything else is 403
with an empty body, and a Warning is logged: `Refused <method> <route> to API token <id>: the action
declares none of its scopes`. Delegated tokens are always confined. Legacy tokens follow
`api_tokens_scope_confinement`:

- `observe` (the default after the upgrade): allowed, with one Warning per token and route per hour
  in each API process: `Legacy API token <id> used <method> <route>, which declares no scope; it
  would be refused under api_tokens_scope_confinement=enforce`.
- `enforce`, or **any other value, a typo included**: confined like a delegated token.

The documented CI recipes and the systemic API use only routes that declare their scopes, so they are
unaffected by enforcement. To move safely:

1. Keep `observe` for at least one minor release. List the legacy tokens still in use:
   ```sql
   SELECT id, name, user_id, scopes, expires_at, last_used_at FROM api_tokens
    WHERE inherits_user_permissions = 1 AND revoked_at IS NULL
      AND (expires_at IS NULL OR expires_at > UTC_TIMESTAMP());
   ```
2. Collect the `Legacy API token … would be refused` Warnings from **every** API instance's log.
   Each names the token id and the route it used beyond its scopes.
3. For each token named there, move its integration to a route that declares a scope (the systemic
   API, the CI routes), or accept that it will stop. Tokens never named can be rotated now (§4).
4. Set enforcement:
   ```sql
   UPDATE settings SET value = 'enforce' WHERE name = 'api_tokens_scope_confinement';
   ```
   It applies within 60 seconds on each API process. Watch for the `Refused … to API token` Warning.
5. To go back, set `observe` again. Nothing is lost either way.

Until step 4, a legacy token is still effectively a credential with every permission of its owner on
every route that only needs a valid user (NR-2026-038).

## 6. Rate limit

Each token has its own fixed one-minute window: its `rateLimitPerMinute` (set by an administrator at
issue, 1–100000) or the default. Over it, the token gets 429 with `Retry-After` and
`{ "error": "rate_limited" }`. Its owner's own sessions and other tokens are unaffected. A legacy
token without its own value moved from no limit at all to the default 120 when version 139 arrived.
To raise one token's budget, issue a replacement with a higher `rateLimitPerMinute` from the
administration route (rotation keeps the old value), or raise the default.

## 7. In-memory caveats

These are held per API process, not in the database:

- the rate-limit windows: with N API instances a token gets up to N times its budget, and a restart
  resets them;
- the last-use throttle: `last_used_at` and `last_used_ip` are written at most once a minute per token
  and process;
- the once-an-hour de-duplication of the observation Warnings and of the allowed-network refusal
  Warnings (§9);
- the 60-second policy cache (§3).

`last_used_ip` is personal data when the owner is a person. Its retention is with the DPO (S77 Q10).

## 8. Token states

`state` in a token's record is a number: 0 *Active*, 1 *Expiring soon*, 2 *Expired*, 3 *Revoked*,
4 *Owner disabled*, 5 *Entity deleted*. Times in token records are UTC, with or without a `Z`.

## 9. Allowed client networks

Since database version 142 a token may carry a list of the client networks it is accepted from: up
to 20 IPv4 or IPv6 addresses or CIDR ranges. A request from any other address is refused before the
token is used. A token without a list (every token issued before version 142, and every token
issued without one) is accepted from anywhere, as before. The norm's annual-rotation exception
lists a network restriction among its conditions (S77, open question 14); this is that control.

**Writing a list.** Each entry is an address (`192.0.2.10`, stored as `192.0.2.10/32`) or a range
written on its network address (`198.51.100.0/24`, `2001:db8::/32`). These are refused, naming the
entry: host names, wildcards, zones (`%eth0`), `/0` (leave the list empty instead), a range with host
bits set (`192.0.2.10/24`: write `192.0.2.0/24`), short or octal IPv4 forms (`192.0.2`, `010.0.0.1`),
and more than 20 entries. An IPv4-mapped IPv6 entry (`::ffff:192.0.2.10`) is stored as its IPv4
form. Exact duplicates collapse, the order sent is kept, and the record shows the canonical forms.

**Where it is set.**

| Action | Route | Who | Rule |
|---|---|---|---|
| Issue with a list | `POST /ApiTokens`, `POST /ApiTokens/mine` with `"allowedNetworks": [ … ]` | As for issuing (§1) | An absent, `null` or empty list issues an unrestricted token |
| Rotate | `…/{id}/rotate` | As for rotating (§4) | The successor keeps the list |
| Replace the list | `PUT /ApiTokens/{id}/allowed-networks` with `{ "allowedNetworks": [ … ] }` | A `configuration` holder | Any list; `[]` lifts the restriction. Widening a token that acts as somebody else runs the on-behalf rule of §1 (403 `owner_more_privileged`); narrowing is always allowed |
| Narrow the list | `PUT /ApiTokens/mine/{id}/allowed-networks`, same body | The token's owner | On a restricted token, only a list whose every entry lies inside the current one: anything else, `[]` included, is 403 `allowed_networks_widened`, so the owner cannot widen **this token's** list. On an unrestricted token, any list |

**What the list does not do.** It restricts the token it is set on, nothing more. A user holding
`api_tokens_own` can still issue a new token for themselves with no list (`POST /ApiTokens/mine`), so the list is
hygiene — it limits a leaked token, not its owner — unless the operator also restricts who may issue tokens
for themselves.

The body is strict: any other field is 400 `unknown_field`; a missing or `null` list, or an entry that
is not a string, is 400 `invalid_body`. A revoked token is 409 `token_revoked`; the plugin-sync token
is 409 `system_token`. When somebody other than the owner changes the list, the owner gets an in-app
notice naming the key id and the new list. Every change is in the audit trail as a change to
`api_tokens.allowed_networks`, and the API logs it at Information. The record and `GET
/Systemic/v1/Whoami` show the list as `allowedNetworks` (`[]` when there is none). The desktop shows
it read-only under the token list; setting it from the desktop is T695.

**What a refused request sees.** 401, exactly as for an unknown or revoked token: the answer does not
say that the secret was right, nor what the list holds. The refusal happens before `last_used_at` and
`last_used_ip` are written, and it spends none of the token's rate budget (§6). The API logs one
Warning per token per hour, per process:

```
API token <keyId> (id <id>) refused: presented from <address>, outside its allowed networks
```

The secret is never logged. If a stored list no longer parses (edited by hand in the database), the
token is refused everywhere and an Error says so; set the list again through the `PUT` route.

**Which address is checked.** The address the API sees on the connection, the same one written to
`last_used_ip`. The API configures no forwarded-header handling, so an `X-Forwarded-For` header sent by
a caller is ignored and cannot widen access. Two consequences for a deployment:

- Behind a reverse proxy or load balancer the API sees the proxy's address. A list that names the
  proxy accepts every client the proxy forwards. Check `last_used_ip` on an existing token: if it is
  the proxy's address, a list cannot tell clients apart until trusted-proxy handling is configured.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` in the API's environment turns on the framework's
  forwarded-header handling **trusting every peer**, so any caller that can reach the API directly
  chooses the address checked. Do not set it on an API reachable other than through the proxy.
  Configuring the proxies the API trusts explicitly is T696.

To restrict a synchronisation token to the host it runs on: read its `last_used_ip` (or ask the
integrator for the host's egress address), then
`PUT /ApiTokens/<id>/allowed-networks` with `{ "allowedNetworks": ["198.51.100.7"] }`, and watch for the
refusal Warning on every API instance after the next scheduled run.

## 10. A token for a register synchronisation

A register (a CMDB, an asset inventory) that keeps units, IT services, applications and hosts in step
through the [systemic API](systemic-api.md#4-a-daily-synchronisation-step-by-step) gets one token,
issued from Administration (or `POST /ApiTokens`) by a `configuration` holder, set as follows:

| Setting | Recommended | Why |
|---|---|---|
| Owner (`actsAsUserId`) | A **dedicated user** for the integration, not an administrator and not a person's account, holding only `asset`, `entities_manage`, `hosts` and `hosts_create`, assigned to the root unit the register manages | The token carries at most its owner's keys, always intersected with what the owner holds now (§2); an administrator's token holds only the keys the administrator holds explicitly. A dedicated user can be disabled without touching anyone, and its login names the writes in the trail |
| Scopes | `entities:read`, `entities:write`, `hosts:read`, `hosts:write`; add `entities:links` only for the application links of IT services, and only after the data-protection decision for the responsible-people route; add `entities:move` only when the register must correct where entities it created sit ([systemic API §3.10](systemic-api.md#310-moving-an-entity-to-another-parent)) | The batch needs both write scopes; `entities:links` is separate so linking people is never a by-product of keeping descriptive data. `entities:write` creates every type the entity configuration marks `tokenCreatable`, and edits what it marks `tokenWritable`, people and classification levels included ([systemic API §3.3](systemic-api.md#33-units-sub-units-it-services-people-organizations-and-classification-levels)); an organization needs global scope, which this binding excludes. `entities:move` changes who sees an entity and its subtree, so it is separate from `entities:write`, issued only with it, and confined to moves between two parents inside the binding |
| Permissions | `asset`, `entities_manage`, `hosts`, `hosts_create` — nothing else | Exactly the keys those scopes require (§2); `global_scope` is not needed and is refused with a binding |
| Binding (`entityId`) | The **root unit** (or organization) the register manages | The token then sees and writes that entity and its descendants only: anything else is 404 to it, and a create elsewhere 403 |
| `rateLimitPerMinute` | Raised for the initial load, e.g. 600 to 3000, then back to the default by a replacement token | An initial load of about 2,600 writes is 2,600 calls one by one — 5,200 with the first-run 428 round trips, about 45 minutes at the default 120 a minute. In batches of 200 it is 13 calls (26 with the round trips), well inside even the default; the raised limit covers reads and single calls around them. A batch counts as one request |
| `expiresAt` | At most 180 days (the default ceiling, `api_tokens_max_lifetime_days`) | The norm's six-month rotation for an integration credential; rotate before it ends (§4) |
| `allowedNetworks` | The synchronisation host's egress address (`198.51.100.7`, or its range) | A stolen secret is useless elsewhere (§9). Behind a reverse proxy the API sees the proxy's address until T696: check `last_used_ip` first |

Then, with the integrator: give the secret through the platform's secret store (it is shown once);
have them call `GET /Systemic/v1/Whoami` and confirm the scopes, binding, expiry, limit and networks;
and after the first scheduled run, read the trail — every write is recorded as
`<owner login> via api token <keyId>` in `audit_logs.actor` (observed: 532 rows for one run of the
T694 observation, every one of them with that actor). The first run of a register that already has
objects in NetRisk answers 409 `host_exists` for hosts a scanner or person created; the integrator
binds its identity to each one once (systemic API §3.2) — a person decides the ones that are not the
same object.

To lower the limit after the initial load, issue a replacement with the default `rateLimitPerMinute`
and revoke the first token (rotation keeps the old value, §6).
