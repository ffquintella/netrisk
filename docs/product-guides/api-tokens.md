# API tokens: policy and operation

> For operators and administrators. What a token carries, the settings that govern it, rotation,
> confinement and how to move older tokens to enforcement safely. Design: [S77](../features/systemic-api-entities-hosts.md).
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
`scope_not_issuable` (a scope not offered at issuance: `risks:read`, `plugins:sync`), `global_scope_with_binding`
(`global_scope` delegated to a token bound to an entity), `invalid_parameter`; 403 `owner_more_privileged`, `entity_outside_scope`, `permission_not_delegable`;
409 `too_many_tokens`, `name_in_use`, `token_not_rotatable`, `system_token`. Each is
`{ "error", "message" }`.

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

A value that is not a number falls back to the default; one out of range is clamped. The 180-day
ceiling matches the corporate security norm's six-month rotation for an integration credential: do
not raise it without the norm's exception record.

```sql
UPDATE settings SET value = '60' WHERE name = 'api_tokens_default_lifetime_days';
```

## 4. Rotation and revocation

Rotation issues a **new delegated token** with the same name, scopes, binding and rate limit and the
default lifetime, linked to the old one (`replacesTokenId` / `replacedBy`), and shows its secret once. The old token's expiry becomes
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
- the once-an-hour de-duplication of the observation Warnings;
- the 60-second policy cache (§3).

`last_used_ip` is personal data when the owner is a person. Its retention is with the DPO (S77 Q10).

## 8. Token states

`state` in a token's record is a number: 0 *Active*, 1 *Expiring soon*, 2 *Expired*, 3 *Revoked*,
4 *Owner disabled*, 5 *Entity deleted*. Times in token records are UTC, with or without a `Z`.
