# Systemic API for entities and hosts, delegated token permissions and the token screens

- Status: **built, pending the security team's and the DPO's gates.** Spec S77, milestone M90 (Track
  4). T580–T594 are done: the token gaps G2–G7 are registered (NR-2026-040 to NR-2026-045) and fixed,
  the scope catalogue and default delegation are in, `/Systemic/v1` Entities, Hosts and Whoami answer,
  `/ApiTokens/mine`, rotation and the desktop screens are in, token writes are attributed via the key
  id, the integrator and operator guides and the change document are written (T593), and the API was
  observed running on 2026-12-22 (T594, four defects fixed). The desktop screens were not observed
  running (T671). Where the delivery departs from this text, the roadmap note of the task says how.
  No decision below has been taken by the product owner; each one is marked with the recommendation
  and the alternative rejected.
- Scope: `Model` (scopes, scope catalogue, systemic DTOs), `DAL` (`api_tokens` columns,
  `api_token_permissions`), `ConsoleClient` (numbered SQL 139), `SharedServices` (the entity property
  policy moved out of the desktop), `ServerServices` (token service, systemic services), `API`
  (authentication handler, confinement requirement, rate limiter, `/Systemic/v1/*`, token
  endpoints), `ClientServices` (a token REST client), `GUIClient` (token screens).

A NetRisk **API token** (`Authorization: Bearer nrk_…`) lets another system call NetRisk without a
person. Today it is built for CI pipelines: its scopes name the vulnerability import routes and the
plugin sync routes and nothing else. This spec does three things:

1. adds a **systemic API** for **entities** and **hosts** — a small, versioned, read-mostly surface
   that a CMDB, an asset inventory or a reporting system can use;
2. lets a token carry an explicit **subset of its owner's permissions** (delegation), and confines
   every new token to the actions that declare one of its scopes;
3. gives the desktop a screen where **a user manages their own tokens** and where **an
   administrator manages everyone's**, including what each token may do.

---

## What the design stands on (verified in code, 2026-12-18)

| Fact | Evidence |
|---|---|
| `nrk_` tokens are a scheme of their own, selected by prefix in the `headerSelector` policy scheme, so **every** policy the API builds accepts them. | `AuthenticationBootstrapper` (`ForwardDefaultSelector`); `PermissionPolicyProvider.GetPolicyAsync` (`AddAuthenticationSchemes("headerSelector", …)`) |
| A token acts as a user. Its claims are the user's login, `api_scope` claims, `api_token_id`, **every permission key of the user** (read live through the principal cache), and the user's role **name**. The `Admin` role claim is never added. | `ApiTokenAuthenticationHandler.BuildClaimsAsync`; `ApiTokenAuthenticationHandlerTest.TestTokenIdentityKeepsSchemeScopesAndWithholdsAdmin` |
| A disabled, locked out or deleted user stops every token acting as them. | `HandleAuthenticateAsync`; `ApiTokenAuthenticationHandlerTest` (departed and locked users) |
| An entity-bound token carries only `entity_id=<bound>`; an unbound one carries its user's assignments and `scope=global` when the user is an administrator or holds `global_scope`. | `BuildClaimsAsync`; `EntityScopeClaims.ForUser`; `TestATokenBoundToAnEntityNeverCarriesGlobalScope`, `TestAnUnboundTokenOfAGlobalScopeHolderCarriesGlobalScopeButNotAdmin` |
| The secret is 256 bits of CSPRNG output, stored as SHA-256, compared with `FixedTimeEquals`, returned once and never again. | `ApiTokensService.IssueAsync`, `AuthenticateAsync`, `HashSecret`; `ApiTokensAndGateTest.TestTheSecretIsNeverStoredAndCannotBeRecovered`, `TestAWrongSecretIsRefusedJustLikeAnUnknownToken`, `TestListingNeverExposesASecret` |
| Scopes are a closed set of five; `Parse` drops unknown names, so an older API reading a newer scope narrows the token, never widens it. | `Model.Findings.ApiTokenScopes`; `ApiTokensAndGateTest.TestScopeParsingDropsUnknownNames` |
| `[RequireApiScope]` checks only token requests and only on the actions that carry it; several attributes on one action are an AND (each is its own filter); a bare one closes the action to tokens. **12 occurrences against roughly 784 action verbs** (counted by `grep` for this spec): 8 ASPM vulnerability actions, 3 plugin-sync actions, the bare one on `ApiTokensController`. | `RequireApiScopeAttribute`; `VulnerabilitiesController.Aspm.cs`; `PluginSyncController` |
| Token issuance, listing and revocation are `configuration`-only and closed to tokens. `EntityId` in the request is **not validated** against anything; `ActsAsUserId` is, since T583's on-behalf part (G3). | `ApiTokensController` (`[PermissionAuthorize("configuration")]`, bare `[RequireApiScope]`, `Issue`) |
| The **desktop already has an API tokens screen**: Administration → API tokens, an inline issue form (name, expiry, scopes), the secret shown once in a card, a grid, revoke without confirmation. It cannot bind an entity, pick an owner, rotate, or show the owner; three column headers are literal English (`Key id`, `Created`, `Usable`), which `LintUi` does not catch because R5 checks `Header` only on headered controls. | `GUIClient/Views/Admin/ApiTokensView.axaml`, `ApiTokensViewModel`; `IFindingsAdminService.IssueApiTokenAsync`; `UiStandardLinter` (R5 attribute list) |
| The **entity map is read without entity scope**: every authenticated user reads every entity, by design of the desktop. Writes are scoped. Hosts carry a DAL query filter by entity scope. | `EntitiesController.ListAll`/`GetOne` (class `RequireValidUser`); `EntitiesService.AuthorizeEntityWrite` (`bypassEntityScope: true`); `NRDbContext.EntityScope.cs` (`Host` filter); `EntityHierarchyEndToEndTest` |
| `GET /Entities` returns the EF `Entity` with all its properties; `GET /Hosts` returns the EF `Host`, including the free-form scanner `Properties` JSON. Host filtering takes Sieve syntax translated to Gridify (`ListQuery`, `FilterBounds.MaxPageSize = 1000`). | `EntitiesController`, `HostsController`; `ServerServices/Filtering/ListQuery.cs`, `FilterBounds.cs` |
| The desktop gates the Entities module on `asset` and the Hosts module on `hosts`; entity writes need `entities_manage` (risk-context properties also `entity_risk_context`), host writes `hosts_create`, host deletes `hosts_delete`. | `ModuleAccess.RequiredPermission`; `EntityPermissions`; `HostsController` |
| The MCP agent tools already define a **reviewed** read and edit surface for entities and hosts: `search_entities`, `get_entity`, `get_entity_relationships`, `search_hosts`, `get_host`, `update_entity_fields` (name, description, objective, technology), `update_host_fields` (comment, os). Entity properties are allowlisted by key and screened for credential-like names and values and personal contact data; withheld values are counted, never shown. That policy lives **in the desktop**. | `GUIClient/Agents/Core/Tools/AgentReadToolCatalog.cs`, `AgentEditToolCatalog.cs`, `AgentReadMap.EntityDetail`; `GUIClient/Agents/Core/AgentDataPolicy.cs` (`SafeEntityProperties`, `Screen`) |
| The MCP model is **a person beside the agent**: registration and every lease approved on screen, leases in 10-minute blocks, `read`/`read_write` mode, a `version` token per item, every write approved. None of that exists for a system calling at 03:00. | S55, `docs/features/agent-mcp-server.md`; `AgentLeases`, `AgentVersions` |
| SCIM tokens (`scim_…`) share the write-only shape but are a separate type for one audience (an IdP provisioning users), with no expiry and no scopes. | `DAL.Entities.ScimToken`; `ScimTokensController` |
| Writes are attributed in `audit_logs.actor` as the login, plus `via agent <id>` for agent requests; a governance override is refused to a token. | `AgentAttribution.AuditActor`; `GovernanceOverrideGuard` (`ThroughApiToken`) |
| The only "step-up" in the API is the FaceID transaction policy, which **passes when the FaceID plugin is off**. S60 lists step-up for a single sensitive action as out of scope; its enrolment ticket asks a Password user for the current password. | `PermissionPolicyProvider` (`RequireValidFaceIdTransaction`); `docs/features/security-key-login.md` *Out of scope*, *Enrolment tickets* |
| Schema is at `db_version` 135. | `src/ConsoleClient/DB/DatabaseInformation.yaml` (`targetVersion: 135`) |

### Gaps in the current token code

None of these is fixed by writing this spec. G1 is registered (NR-2026-038) and, since T585, enforced
for delegated tokens and observed for legacy ones. **G4–G7 are registered and fixed** (T580: NR-2026-042
to NR-2026-045; T583, T586), each with tests seen failing first — G5's MariaDB test is Docker-only and
was not run. **G2 and G3 are fixed** (NR-2026-040, NR-2026-041): G2 by T582
(`ApiTokenAdminOnlyRefusalTest`, `ApiTokenAuthenticationHandlerTest.TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim`,
both seen failing first), G3 by T583's on-behalf part (`ApiTokensControllerTest`, seen failing first;
`ApiTokenOnBehalfPolicyTest`, written with the fix). G7's issuance half, the hash in the trail, is
fixed too (`AuditableContextTest.TestTheTokenHashNeverReachesTheTrail`, seen failing first).

| # | Gap | Where | Provisional severity | To be proven by |
|---|---|---|---|---|
| G1 | **A token is not confined to the actions that declare its scope** (NR-2026-038). Precisely, a token whose only scope is `risks:read`: is refused on the 8 ASPM actions and the 3 plugin-sync actions (each declares other scopes) and on `ApiTokensController` and `GET /plugins/sync/status` (bare `[RequireApiScope]`); is **not** caught by `PluginsSyncTokenConfinementRequirement` (that confines only a `plugins:sync`-only token); and therefore **reaches every other action its owner's claims satisfy** — all `RequireValidUser` actions (44 controllers declare it at class level), every `[PermissionAuthorize(k)]` action for the owner's keys, **including writes**, and including the *non-ASPM* `VulnerabilitiesController` actions that `vulnerabilities:*` was meant to guard. **No action declares `risks:read`**, so that scope enables nothing by itself: it is indistinguishable from any other non-sync scope. | `RequireApiScopeAttribute`; `PluginsSyncTokenConfinement.IsConfined`; `ValidUserRequirementHandler` | Medium (registered) | `PluginSyncTokenConfinementTest.OtherTokensAreUnaffected` already shows it; the new inventory test of T585 |
| G2 | **A token can pass `RequireAdminOnly`.** The handler adds `ClaimTypes.Role = <role name>` for any role. The seeded role 1 is named `Administrator` (`DB/Data/1.sql`), and `AdminClaims.IsAdministrator` — the `RequireAdminOnly` rule — accepts `Administrator`. So a token of a user in that role, with **any** non-sync scope, reaches every admin-only action that does not declare a scope: user deletion, `PUT /Users/{id}/permissions`, roles, configuration. The existing test sets no role, so "never Admin" is established for the `Admin` claim only. | `ApiTokenAuthenticationHandler.BuildClaimsAsync` (`claims.Add(new Claim(ClaimTypes.Role, principal.RoleName))`); `AdminClaims`; `UsersController` | **High**, provisional | `ApiTokenAuthenticationHandlerTest.TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim`; pipeline test `ApiTokenAdminOnlyRefusalTest` (`PUT /Users/{id}/permissions` → 403) |
| G3 | **On-behalf issuance escalates `configuration` to anyone.** `Issue` takes `ActsAsUserId` as given: a non-administrator `configuration` holder can mint a token acting as an administrator and receive that user's permission keys, global scope and (with G2) admin-only actions. An unknown user id is an FK failure answered 500. | `ApiTokensController.Issue` (`var actsAs = request.ActsAsUserId ?? user.Value`) | **High**, provisional | `ApiTokensControllerTest.TestOnBehalfOfAnAdministratorIsRefusedToANonAdministrator`, `TestOnBehalfOfAnUnknownUserIs400` |
| G4 | **Entity binding overrides the owner's scope instead of narrowing it.** The binding replaces the owner's entity claims and is never checked at issue or at authentication, so a token bound to an entity its owner (and its issuer) cannot see reads and writes that entity's subtree. | `BuildClaimsAsync` (binding branch); `ApiTokensService.IssueAsync` (no check on `entityId`) | Medium, provisional | `ApiTokenAuthenticationHandlerTest.TestABindingOutsideTheOwnersScopeIsRefused`; `ApiTokensServiceDelegationTest.TestABindingOutsideTheIssuersScopeIsRefusedBeforeAnyExistenceCheck` |
| G5 | **Deleting the bound entity unbinds the token.** `fk_api_tokens_entity_id` is `ON DELETE SET NULL`, so the token silently becomes unbound and carries its owner's whole scope. | `NRDbContext.Aspm.ConfigureApiTokens` | Medium, provisional | `DAL.IntegrationTests/ApiTokenEntityDeletionTests.TestDeletingTheBoundEntityDisablesTheToken` (Docker) |
| G6 | **`rate_limit_per_minute` is stored and shown but never read.** The only API-wide limiter partitions by `User.Identity.Name` — for a token, its owner's login — so a token shares (and can exhaust) its owner's interactive budget, 1000 requests a minute. | `ApiToken.RateLimitPerMinute` has no reader outside issuance and the view; `ConfigurationBootstrapper.RegisterConfiguration` | Low, provisional | `ApiTokenRateLimitTest.TestATokenOverItsLimitIs429AndItsOwnerIsNot` |
| G7 | **Every authenticated token request writes an audit row, and issuance writes the secret hash into the trail.** `TouchAsync` saves `last_used_at` through an `AuditableContext`, which audits every changed entry; `ValueExcludedProperties` excludes only `User.Password`. The hash of a 256-bit secret is not reversible, so this is volume and hygiene, not disclosure. | `ApiTokensService.TouchAsync`; `AuditableContext.BeforeSaveChanges`, `ValueExcludedProperties` | Low, provisional | `ApiTokensServiceDelegationTest.TestTouchWritesAtMostOncePerMinute`; `AuditableContextTest.TestTheTokenHashNeverReachesTheTrail` |

**Consequence until they are closed** (repeating NR-2026-038's advice, now stronger): treat any
token as holding every permission of its owner (no longer, since T582, the owner's administrative
rights); issue tokens only for a dedicated, minimally permitted user that is **not** in the
`Administrator` role.

---

## Goals and non-goals

Goals:

- An external system can **list, search and read** entities and hosts in its token's entity scope,
  incrementally, through a contract that does not change when the desktop's screens do.
- It can **create and update** hosts and entities through a narrow, reviewed set of fields, with
  optimistic concurrency, and nothing else.
- A token carries **no more than its owner**, and usually much less: an explicit permission subset,
  checked against the owner's live permissions on every request; never a role.
- Every new token is **confined** to the actions that declare one of its scopes, which makes a scope
  mean what it says.
- A user who is allowed to can issue, rotate and revoke **their own** tokens; an administrator sees
  and manages **everyone's**, and can issue a token acting as someone else only within both people's
  rights.
- **Existing tokens keep working** with their current semantics, except where a gap fix (G2–G5)
  deliberately closes an escalation; each such change is its own task and release note.

Non-goals:

- **Deletion** through the systemic API (entities, hosts, services). Deletion stays with people.
- Risk-context properties (criticality, internet exposure, classification), the entity parent,
  status, links and person records through tokens. They move the risk index and personal data. (S82 and
  T702 amend this: a token creates a person and edits its name. S82 D10, T719, amends the parent: a token that
  also holds `entities:move` moves an entity between two parents inside its scope.)
- A systemic API for risks, incidents or assessments (`risks:read` is discussed only as a gap, Q3).
- OAuth 2.0 client credentials, mTLS client certificates, or a token exchange. `nrk_` stays the
  credential.
- A non-interactive **service-account user type** (Q9). Until it exists, "a dedicated, minimally
  permitted user" is the advice.
- Changing SCIM tokens or the MCP agent model.

---

## Overview

```
 External system ──HTTPS, Bearer nrk_<keyId>_<secret>──▶ API
   │
   │ 1 ApiTokenAuthenticationHandler
   │     token usable? (not revoked, not expired, not "bound but entity gone")      G5
   │     owner enabled, not locked out
   │     permission claims = delegated ∩ owner's live keys        (legacy: owner's keys)
   │     no role claim, never Admin                                                  G2
   │     entity: binding if inside owner's current scope, else refuse                G4
   │     global scope only when 'global_scope' is delegated and the owner grants it
   │ 2 rate limiter, partition = api_token_id, limit = token's or default            G6
   │ 3 policy: ValidUser + Permission/legacy rule
   │     + ApiTokenScopeConfinementRequirement (action must declare one of the scopes)
   │       enforce for delegated tokens, observe|enforce for legacy tokens           G1
   │ 4 [RequireApiScope(entities:read)] etc. on every /Systemic/v1 action
   │ 5 service: entity scope (DAL filter for hosts, explicit filter for the entity map),
   │     server-side property policy, DTO projection, ETag
   ▼
 MariaDB   audit_logs.actor = "<login> via api token <keyId>"
```

---

## D1 — One token model, extended

**Chosen:** extend `api_tokens`, the `nrk_` scheme and `ApiTokenAuthenticationHandler`. A token
issued under this spec is a *delegated* token (`inherits_user_permissions = 0`); every token that
exists today is a *legacy* token (`= 1`).

**Rejected:** a separate "integration token" type with its own table and handler. It would duplicate
authentication, revocation, rate limiting and the screen, and give operators two lists to audit. SCIM
keeps its own type because its audience and blast radius are different (it provisions users); a
system reading hosts is not.

What the MCP lease model contributes, and what it does not:

| MCP concept (S55) | Here |
|---|---|
| `read` vs `read_write` lease | `:read` vs `:write` scopes |
| Lease length in 10-minute blocks | Token expiry, required, with rotation (D8) |
| `version` per item, stale edit refused | `ETag` / `If-Match` on every write (D6) |
| Property allowlist, withheld counts | The same allowlist, moved server-side (D5) |
| `<login> via agent <id>` in the trail | `<login> via api token <keyId>` (T591) |
| Every write approved on screen | **Not applicable** — no person is present; replaced by the narrow write surface, delegation and confinement |

## D2 — Scopes: four new, resource:verb

| Scope | Meaning | Required permissions | Optional permissions |
|---|---|---|---|
| `entities:read` | List, search and read entities and their hierarchy | `asset` | `global_scope` |
| `entities:write` | Create entities and change their descriptive fields | `asset`, `entities_manage` | `global_scope` |
| `hosts:read` | List, search and read hosts and their services | `hosts` | `global_scope` |
| `hosts:write` | Create hosts, change their descriptive fields, add services | `hosts`, `hosts_create` | `global_scope` |
| `vulnerabilities:read` *(existing)* | unchanged | `vulnerabilities` | `global_scope` |
| `vulnerabilities:import` *(existing)* | unchanged | `vulnerabilities`, `vulnerabilities_create` | `global_scope` |
| `vulnerabilities:write` *(existing)* | unchanged | `vulnerabilities`, `vulnerabilities_update` | `global_scope` |
| `risks:read` *(existing)* | declared by no action (G1, Q3) | `riskmanagement` | `global_scope` |
| `plugins:sync` *(existing)* | system-provisioned only; not offered on screen | `plugins_sync` | — |

The table is a new `Model.Findings.ApiTokenScopeCatalog` (name, description resource key, required
and optional permission keys). `ApiTokenScopes.All`, `Parse` and `Unknown` keep their behaviour.

`asset` is the permission the desktop's Entities module needs (`ModuleAccess`); the server's own
entity reads need only a valid user, and the systemic API deliberately keeps the stricter module
rule, as the MCP tools do.

**Why not more.** A scope per endpoint, an `:admin` or `:delete`, or a single `integration` scope
were considered. The first makes the vocabulary unreadable for an operator (the reason
`ApiTokenScopes` gives for being closed); deletion is a non-goal; a single scope cannot express "this
inventory system only reads". Four names that match the existing `vulnerabilities:*` pattern are
enough for the integrations in view.

## D3 — Delegation: an explicit permission subset, intersected live

A delegated token stores the permission keys it may use (`api_token_permissions`). On **every
request** the handler issues `Permission` claims for:

```
effective = delegated ∩ owner's current permission keys (principal cache, invalidated on save)
```

Rules, all enforced by the server at issue and rotation:

1. `delegated ⊆ issuer's keys ∩ owner's keys` (self-service: issuer = owner). The Admin role and the
   administrator flag are never delegable; only permission keys are.
2. `delegated ⊆ ⋃ (required ∪ optional)` of the chosen scopes. A key no chosen scope uses is
   refused (`permission_not_used_by_scope`): it could only matter outside the token's confinement.
3. Every chosen scope's **required** keys must be in `delegated`, or the request is refused
   (`scope_needs_permission`, naming the scope and the key) — a token never holds a scope it cannot
   use.
4. **Global scope is explicit.** A delegated token is unrestricted only when `global_scope` is
   delegated **and** the owner currently grants global scope (`EntityScopeClaims.GrantsGlobalScope`:
   the administrator flag or the key). For an administrator owner, `global_scope` is offered as
   delegable even though administrators do not hold the key.
5. A delegated token carries **no role claim** at all, so no role-name policy (`RequireAdminOnly`,
   `RequireRiskmanagement`'s `Administrator` branch, …) can admit it.
6. A person's request (own or on behalf) names only scopes offered at issuance — `risks:read` and
   `plugins:sync` are 400 `scope_not_issuable` — and `global_scope` beside an entity binding is 400
   `global_scope_with_binding` (the T590 review; the plugin-sync provisioner's path is not a person's). A
   rotation carries the old token's scopes forward rather than choosing any, so the first half applies at
   issue only; the second applies at rotation too.

**When the owner changes.** Losing a delegated permission removes it from the token at once (the
intersection); regaining it restores it. The screen marks such a key *dormant* rather than hiding
it, so an administrator sees why a token stopped working. A role change never adds anything the
token was not delegated.

**Rejected:** snapshotting the owner's permissions at issue (the token would outlive a demotion and
be more than its owner); scopes alone (no way to withhold global scope or to show what a token can
do as permissions); any subset of the owner's keys (a token holding `configuration` or
`hosts_delete` would be inert under confinement but alarming in a list, and open the moment
confinement were relaxed).

**Legacy tokens** keep `inherits_user_permissions = 1` and are built exactly as today, except for
the gap fixes (T582: no role claim; T583: binding checks). They are labelled *Legacy — carries every
permission of its owner* on screen, and **rotating** one turns it into a delegated token, pre-filled
with its scopes' required keys.

## D4 — Confinement

`ApiTokenScopeConfinementRequirement`, added to every policy `PermissionPolicyProvider` and
`DefaultPolicyProvider` build (beside `PluginsSyncTokenConfinementRequirement`, which it subsumes
and replaces once proven equivalent), refuses a token request whose action does not declare, through
`[RequireApiScope]`, at least one scope the token holds:

- **Delegated tokens: always enforced.**
- **Legacy tokens:** governed by the setting `api_tokens_scope_confinement`:
  `observe` (default after upgrade — allow, log one Warning per token and route per hour with the
  token id, never the token) or `enforce`. The product owner flips it (Q1). The screen shows, per
  legacy token, the last undeclared route it used, so an operator knows what an enforcement would
  break.
- Human requests are never affected; no request (no `HttpContext`) fails closed — the T406 rules.

This closes NR-2026-038 for every token issued after T585, and for all tokens once enforced.

## D5 — The systemic surface: dedicated, versioned, projected

**Chosen:** new controllers `SystemicEntitiesController` and `SystemicHostsController` under
`/Systemic/v1/`, returning DTOs in `Model.Systemic`, never EF entities.

**Rejected:** putting `[RequireApiScope]` on the existing `EntitiesController` and
`HostsController`. They return EF entities (`Host.Properties`, navigation collections), the entity
map is unpaged and unscoped for reads, and their shape follows the desktop's needs — a contract an
external system cannot depend on (G-002: an explicit, versioned contract exposing only what is
needed). The existing controllers are **not** changed for people; for tokens they become unreachable
once confinement applies, since they declare no scope.

**One property policy, server-side.** `AgentDataPolicy`'s allowlist and screens
(`SafeEntityProperties`, `EntityReferenceProperties`, `Screen`, `LooksLikeSecretValue`,
`IsPersonalContactName`) move to `SharedServices/DataPolicy/EntityPropertyPolicy.cs`; the desktop
agent tools call it there. Two lists would drift. The S52/T362 data-class exclusion stays
desktop-side for now (it has no server setting); the systemic API applies its floor — sensitive
personal data and children's data — by withholding **every property of a `person` entity** (Q13).

## D6 — Endpoints

Every action: `[PermissionAuthorize(<required permission>)]` (or two attributes when two are
required), `[RequireApiScope(<scope>)]`, no `[AllowAnonymous]`, so
`ControllerAuthorizationInventoryTest` passes unchanged. People may call them too, with the same
permissions.

Common rules:

- **Paging:** `page` (1-based), `pageSize` default 50, **maximum 200** (silently clamped, as
  `FilterBounds` does); body `{ items, total, page, pageSize, hasMore }` plus `X-Total-Count`.
- **Filtering:** named query parameters only, no free Sieve/Gridify expression (a free filter over a
  DTO with a mapper is a second contract to secure). Text parameters are capped at 100 characters.
- **Out of scope = not found.** A read or `PATCH` of an id outside the token's effective scope
  answers **404**, identical to a missing id. A create naming a parent or target entity outside it
  answers **403 `entity_outside_scope`**, checked **before** existence (the T282 rule), so ids cannot
  be probed.
- **Writes** require `If-Match` with the `etag` a read returned: none → **428**, stale → **412**
  with the current `etag`. The ETag is a SHA-256 over exactly the fields the DTO exposes (as
  `AgentVersions` does over what an agent reads), so it reveals nothing withheld.
- **Strict schema:** an unknown field in a body → **400 `unknown_field`** naming it (no mass
  assignment); errors are `{ error, message }`, never a stack trace.
- **Entity scope for the entity map:** filtered by the token's effective scope (binding subtree, or
  the owner's assignments with descendants, or everything when global) — **stricter than the
  desktop**, which reads the whole map (Q4).

| # | Route | Verb | Scope | Permission | Entity scope | Paging / filters | Response / body |
|---|---|---|---|---|---|---|---|
| 1 | `/Systemic/v1/Entities` | GET | `entities:read` | `asset` | filtered as above; a `parentId` outside the scope is an empty page, as a missing one | `type`, `parentId`, `q` (the shown name contains; a withheld name matches nothing and sorts as none), `status`, `updatedSince` (UTC), `sort` = `name`\|`id`\|`updatedAt` | `Page<SystemicEntitySummary>` {id, type, name, status, parentId, createdAt, updatedAt, etag} |
| 2 | `/Systemic/v1/Entities/{id:int}` | GET | `entities:read` | `asset` | 404 outside | — | `SystemicEntityDetail` {summary, properties[{key, value}] after `EntityPropertyPolicy`, withheld {personal, secret, undeclared, outOfScopeReference}, etag}; a reference property pointing outside scope is withheld and counted |
| 3 | `/Systemic/v1/Entities/{id:int}/Children` | GET | `entities:read` | `asset` | children in scope only | `page`, `pageSize` | `Page<SystemicEntitySummary>` |
| 4 | `/Systemic/v1/Entities/Types` | GET | `entities:read` | `asset` | n/a | — | entity type names and, per type, the property keys the policy exposes and the ones a token may write |
| 5 | `/Systemic/v1/Entities` | POST | `entities:write` | `asset` + `entities_manage` | parent must be in scope (403 before existence) | — | body {type, parentId, name, description?, objective?, technology?}; type must be creatable by tokens (not `person`, not `organization`, not `securityClassificationLevel` — amended by T702: the entity configuration's `tokenCreatable` alone decides, and 2.13 marks the three) and allowed under the parent by the entity configuration's `isRoot`/`allowedChildren` — which `AuthorizeEntityWrite` does **not** check today (T518), so T588 enforces it for this route or T518 lands first; 201 + detail |
| 6 | `/Systemic/v1/Entities/{id:int}` | PATCH | `entities:write` | `asset` + `entities_manage` | 404 outside | `If-Match` | body any of {name, description, objective, technology} where the type has the property — the `update_entity_fields` set; 200 + detail |
| 7 | `/Systemic/v1/Hosts` | GET | `hosts:read` | `hosts` | DAL host filter | `q` (host name or FQDN contains), `ip` (exact), `fqdn` (exact), `entityId` + `includeDescendants`, `status`, `source`, `verifiedSince`, `sort` = `hostName`\|`id`\|`lastVerificationDate` | `Page<SystemicHostSummary>` {id, hostName, ip, fqdn, os, macAddress, status, source, entityId, registrationDate, lastVerificationDate, etag}; **never** `properties` |
| 8 | `/Systemic/v1/Hosts/{id:int}` | GET | `hosts:read` | `hosts` | 404 outside | — | `SystemicHostDetail` {summary, comment, services[{id, name, protocol, port}], openFindings {critical, high, medium, low, none} **only when the token also holds `vulnerabilities:read`**, else `null` with `findingsWithheld: true`, etag} |
| 9 | `/Systemic/v1/Hosts` | POST | `hosts:write` | `hosts` + `hosts_create` | `entityId` must be in scope (403 before existence); a sole-claim token files it under its claim (`FileUnderSoleClaim`) | — | body {hostName, ip?, fqdn?, os?, macAddress?, comment?, status?, entityId?}; `source` is set by the server to `systemic-api`; **409 `host_exists`** with the existing id when an **in-scope** host has the same IP or FQDN; 201 + detail |
| 10 | `/Systemic/v1/Hosts/{id:int}` | PATCH | `hosts:write` | `hosts` + `hosts_create` | 404 outside; a new `entityId` must be in scope | `If-Match` | body any of {hostName, ip, fqdn, os, macAddress, comment, status, entityId}; an `entityId` change is stamped `EntitySources.Manual` (T282); 200 + detail |
| 11 | `/Systemic/v1/Hosts/{id:int}/Services` | POST | `hosts:write` | `hosts` + `hosts_create` | 404 outside | `If-Match` (the host's) | body {name, protocol, port?}; 409 `service_exists` on the same triple; 201 |
| 12 | `/Systemic/v1/Whoami` | GET | any scope (declares all) | `RequireValidUser` | n/a | — | the calling token: id, key id, name, owner login, scopes, effective and dormant permissions, binding, global or not, expiry, rate limit; 404 for a person |

Validation limits: host name and FQDN ≤ 255, IP parsed as IPv4/IPv6, MAC normalised to
`00-00-5E-00-53-01` form, comment ≤ the agent note length, entity texts ≤ the agent edit limits
(`AgentEditLimits`, moved with the policy).

Example (generic):

```http
GET /Systemic/v1/Hosts?fqdn=app01.example.com HTTP/1.1
Authorization: Bearer nrk_3f9c1a2b4d5e6f70_<secret>

200 OK
X-Total-Count: 1
{"items":[{"id":1042,"hostName":"app01","ip":"192.0.2.10","fqdn":"app01.example.com",
 "os":"Linux","macAddress":"00-00-5E-00-53-01","status":1,"source":"systemic-api",
 "entityId":17,"registrationDate":"2026-10-01T12:00:00Z","lastVerificationDate":null,
 "etag":"\"b64:…\""}],"total":1,"page":1,"pageSize":50,"hasMore":false}
```

## D7 — Token model changes

| Concern | Rule |
|---|---|
| Expiry | **Required** for every new token. Default `api_tokens_default_lifetime_days` = 90; ceiling `api_tokens_max_lifetime_days` = 180 (norm: integration credentials rotate within 6 months); the setting cannot exceed 365, and a value above 180 needs the annual-exception record (Q6). A request without `expiresAt` gets the default and the response says so; it never gets "no expiry". |
| Binding | Optional. Must be inside the **issuer's and the owner's** current scope at issue (403 `entity_outside_scope` before existence), and inside the owner's current scope at **every** request (delegated tokens: refused, 401, Warning logged; legacy tokens: after T583, see Q2). Covers the entity and its descendants (`EntityTree`). `is_entity_bound` makes a deleted entity disable the token instead of unbinding it (G5). |
| Issue on behalf | Only through the administration endpoint, only by a `configuration` holder, only for an enabled user; the rules of D3 apply with the issuer's keys; an administrator owner only when the issuer is an administrator (403 `owner_more_privileged`); recorded as `created_by_id ≠ user_id`; the owner is notified in-app (T591). |
| Self-service | `api_tokens_own` (new permission, granted to nobody by the seed, given through profiles like any other — the norm: authorization by profile). The holder issues only as themselves; at most `api_tokens_max_active_per_user` (default 10) usable tokens (409 `too_many_tokens`); names unique among the owner's usable tokens (409 `name_in_use`). |
| Rotation | `POST …/{id}/rotate`: a new delegated token with the same name, scopes, permissions (legacy: the required set), binding and owner, a fresh expiry; the old one's `expires_at` becomes `min(current, now + overlap)` with `api_tokens_rotation_overlap_hours` default 24, maximum 168; `replaces_token_id` links them. The new secret is shown once. |
| Revocation | Immediate and irreversible, as today; `revocation_reason` = Manual \| Rotated \| OwnerRemoved \| Policy; the owner can revoke a token issued on their behalf. |
| Last use | `last_used_at` and `last_used_ip`, written **at most once a minute per token** (in-memory throttle), outside the audit trail's per-request path (G7). |
| Secret | Unchanged: 256 bits, SHA-256 at rest, `FixedTimeEquals`, shown once. `SecretHash` joins `AuditableContext.ValueExcludedProperties` (G7). |
| Rate limit | A second limiter partitioned by `api_token_id`, limit = the token's `rate_limit_per_minute` or `api_tokens_default_rate_limit_per_minute` (default 120); 429 with `Retry-After`. Only `configuration` holders set a per-token value (G6). |
| Fresh proof | Issue and rotate ask a Password account for its current password, as S60's enrolment ticket does; key and SAML accounts proceed without step-up until one exists (Q5). |

### Database version 139 (described, not written)

> Renumbered from 136, then from 137, then from 138: T603 (S79, plugin approval) was built first and
> took 136, T452 (S61, dashboard layouts) then took 137 and T460 (S61, organisation default layout)
> took 138; numbered versions apply contiguously.

Two-step ritual: EF migration `ApiTokenDelegation` (model + snapshot), its SQL generated with
`migrationScript.sh` from the previous migration, then split into the numbered files and
`targetVersion: 139`.

`Structure/139.sql` — no transaction, every statement guarded:

- `api_tokens`: `ADD COLUMN IF NOT EXISTS`
  - `inherits_user_permissions tinyint(1) NOT NULL DEFAULT 1` — existing rows become legacy; the
    service always writes 0 for new tokens;
  - `is_entity_bound tinyint(1) NOT NULL DEFAULT 0`;
  - `replaces_token_id int(11) NULL` + **unique** `uq_api_tokens_replaces_token_id` (one successor per token,
    so of two racing rotations the second is 409 `token_not_rotatable`; `revoked_at` is an EF concurrency
    token, so ending the old token never overwrites a revocation that saved first) +
    `fk_api_tokens_replaces_token_id` → `api_tokens(id)` `ON DELETE SET NULL`
    (`ADD CONSTRAINT … FOREIGN KEY IF NOT EXISTS`);
  - `revocation_reason int(11) NULL` (C# enum `ApiTokenRevocationReason`, explicit `HasConversion`);
  - `last_used_ip varchar(45) NULL` (never `char(n)`).
- `CREATE TABLE IF NOT EXISTS api_token_permissions` — `id int(11)` PK, `api_token_id int(11) NOT
  NULL`, `permission_id int(11) NOT NULL`, `created_at datetime NOT NULL`;
  `uq_api_token_permissions_api_token_id_permission_id`, `idx_api_token_permissions_permission_id`;
  `fk_api_token_permissions_api_token_id` (CASCADE), `fk_api_token_permissions_permission_id`
  (CASCADE: deleting a permission narrows tokens, never widens them). utf8mb4 / unicode_ci like
  `api_tokens`.
- `fk_api_tokens_entity_id` stays `ON DELETE SET NULL`; `is_entity_bound` is what fails closed.

`Data/139.sql` — one transaction, pure DML:

- `UPDATE api_tokens SET is_entity_bound = 1 WHERE entity_id IS NOT NULL AND is_entity_bound = 0`;
- `INSERT IGNORE INTO permissions (key, …) VALUES ('api_tokens_own', 'Able to issue their own API
  tokens', …)` — the `Data/119.sql` pattern;
- `INSERT IGNORE INTO settings` rows: `api_tokens_default_lifetime_days` 90,
  `api_tokens_max_lifetime_days` 180, `api_tokens_rotation_overlap_hours` 24,
  `api_tokens_default_rate_limit_per_minute` 120, `api_tokens_max_active_per_user` 10,
  `api_tokens_scope_confinement` `observe`;
- `__EFMigrationsHistory` insert with `ON DUPLICATE KEY UPDATE`; the `db_version = '139'` bump last.

`SchemaUpgradeIdempotenceTest`, `SchemaUpgradeTableReferencesTest`, `SchemaUpgradeRetryTests` and
`StringColumnTypeGuardTest` cover it without new code; `SecretVaultService.CountReferencesAsync` is
untouched (no credential column is added).

## D8 — API surface for the screens

`ApiTokensController` (administration) keeps `[PermissionAuthorize("configuration")]` and the bare
`[RequireApiScope]` (no token mints or manages tokens). Ids get `:int` constraints so `mine` cannot
be read as an id.

| Route | Verb | Change | Purpose |
|---|---|---|---|
| `/ApiTokens` | GET | + `userId`, `state` filters | All tokens. `ApiTokenView` gains: owner login and name, issuer, `inheritsUserPermissions`, delegated and dormant keys, entity name, `isEntityBound`, `state` (Active, ExpiringSoon ≤ 14 days, Expired, Revoked, OwnerDisabled, EntityDeleted), `replacesTokenId`, `replacedByTokenId`, `revocationReason`, `lastUsedIp`, `lastUndeclaredRoute` (legacy). Additive JSON: older desktops ignore the new fields. |
| `/ApiTokens/{id:int}` | GET | new | One token with effective permissions now. |
| `/ApiTokens/scopes` | GET | unchanged | Kept for older desktops. |
| `/ApiTokens/scope-catalog` | GET | new | The D2 table, without `plugins:sync`; `risks:read` flagged *declared by no action*. |
| `/ApiTokens/delegable?userId=` | GET | new | What the caller may delegate when issuing as that user: keys (key, name, description) = issuer ∩ owner, and whether global scope is offerable. |
| `/ApiTokens` | POST | + `permissions[]`, guardrails | Issue, possibly on behalf. Without `permissions` (an older desktop) the token gets its scopes' required keys; without `expiresAt`, the default lifetime. |
| `/ApiTokens/{id:int}/revoke` | POST | + optional `reason` | Revoke any token. |
| `/ApiTokens/{id:int}/rotate` | POST | new | Rotate any token. |

`MyApiTokensController` — `[Route("ApiTokens/mine")]`, `[PermissionAuthorize("api_tokens_own")]`,
bare `[RequireApiScope]`. A token that is not the caller's answers **404**.

| Route | Verb | Purpose |
|---|---|---|
| `/ApiTokens/mine` | GET | The caller's tokens, including those issued on their behalf. |
| `/ApiTokens/mine/delegable` | GET | The caller's delegable keys and global-scope offer. |
| `/ApiTokens/mine` | POST | Issue as oneself. An `actsAsUserId` or `rateLimitPerMinute` field is refused (400 `unknown_field`). |
| `/ApiTokens/mine/{id:int}/rotate` | POST | Rotate one's own token. |
| `/ApiTokens/mine/{id:int}/revoke` | POST | Revoke one's own token. |

**Why `configuration` and not a new administrative permission:** it is who manages tokens today, and
adding `api_tokens_admin` would split one duty across two keys without removing an escalation; the
escalation (G3) is closed by the D3/D7 rules, not by the key's name (Q7).

---

## The desktop screens

### Placement

- **My tokens:** a new **API tokens** tab in the Account window (`UserInfo`, opened from the
  navigation bar's account button), beside *Security keys*. Always present; its content depends on
  `api_tokens_own` (or the administrator flag).
- **All tokens:** the existing **Administration → API tokens** section, unchanged in place, rebuilt
  in content. Its hint loses "CI" (`AdminApiTokensHintMSG`).
- Both host one `UserControl`, `ApiTokenListView`, over `ApiTokenListViewModel(ApiTokenListMode.Own |
  All)` — IX-5 "one job, one UI". Issue is an **editor dialog** (`IssueApiTokenDialog`,
  `DialogWindowBase<IssuedApiToken?>`); the secret is a **utility dialog** (`ApiTokenSecretDialog`,
  `DialogWindowBase<bool>`, `LockSize`); revoke and rotate use the app-wide Yes/No confirmation
  (IX-4). The inline issue form and the inline secret card of today's view are removed (IX-1: create
  flows are modal editor dialogs).
- REST calls move from `IFindingsAdminService` to a new `ClientServices` `IApiTokenService` /
  `ApiTokenRestService`; the old methods delegate to it for one release, then go.

### List (archetype B, Register)

```
┌ API tokens ─────────────────────────────────────────────────────────────────────────────────┐
│ [🔑+] [🔄] [🔑✕]   Owner [ All owners ▾ ]  State [ Usable ▾ ]  [☐ Show revoked]   [⟳]       │  operation buttons, tooltips
├─────────────────────────────────────────────────────────────────────────────────────────────┤
│ Name        Owner     Key id     Scopes                    Entity        Expires     State   │
│ cmdb-sync   svc-cmdb  3f9c1a2b…  hosts:read, hosts:write   Application A in 41 days  ✔ Active│
│ ci-webapp   svc-ci    a17be0c4…  vulnerabilities:import    —             in 6 days   ⏱ Expires soon │
│ old-report  svc-rep   c0ffee12…  risks:read                —             never       ⚠ Legacy │
├─────────────────────────────────────────────────────────────────────────────────────────────┤
│ cmdb-sync — acts as svc-cmdb · issued by admin on 2026-11-02 · replaces 77                  │  read-only detail
│ Permissions: hosts ✔  hosts_create ✔  global_scope ✕ dormant (owner no longer holds it)     │
│ Last used 2026-12-18 09:14 from 192.0.2.25 · 120 requests/min                               │
├─────────────────────────────────────────────────────────────────────────────────────────────┤
│ 3 tokens · 1 expiring within 14 days                                                        │  statusBar
└─────────────────────────────────────────────────────────────────────────────────────────────┘
```

- *Own* mode has no Owner column or filter and no per-token rate limit.
- State is an icon **and** text (`successIcon`, `cautionIcon`, `errorIcon` on a `MaterialIcon`,
  then the localised word) — never colour alone (ui-standard §2.6).
- Toolbar order: Issue · Rotate · Revoke, then Reload (§4.5). Rotate and Revoke are disabled with a
  tooltip saying why (nothing selected, already revoked, system token) — IX-4 *Blocked action*.
- A legacy token's detail carries a `formCard caution` notice: *Legacy token: carries every
  permission of its owner. Rotate it to choose its permissions.* and, in *All* mode, the last
  undeclared route it used.
- The plugin-sync token shows as *System (plugin sync)*: Rotate disabled with that reason; Revoke
  allowed, with S57's forced-rotation note.

Empty and error states (each a `TextBlock` in the list area, never a blank grid):

| Situation | Text (key) | Action |
|---|---|---|
| Own, no permission | `ApiTokenNoPermissionMSG` | none; toolbar disabled with the same tooltip |
| Own, no tokens | `NoApiTokensMSG` (rewritten for any system, not only CI) | Issue |
| All, filters match nothing | `ApiTokenNoMatchMSG` | — |
| Load failed | the service's message (route, status, who answered — today's behaviour) | Retry (`type2`) |

### Issue dialog (editor, 760×640, minimum 640×520, resizable)

```
┌ Issue an API token ─────────────────────────────────────────────────────┐
│ ┌ Token ────────────────────────────────────────────────────────────┐   │
│ │ Name [ cmdb-sync              ]   Expires [ 2027-03-18 ▾ ]         │   │  ≤ max lifetime; hint shows it
│ │ Acts as [ svc-cmdb ▾ ]   (All mode only; Own mode shows your name)│   │
│ └───────────────────────────────────────────────────────────────────┘   │
│ ┌ Access ───────────────────────────────────────────────────────────┐   │
│ │ Scopes  ☑ hosts:read   Read hosts and their services              │   │
│ │         ☑ hosts:write  Create hosts and change their details      │   │
│ │         ☐ entities:read …        (only scopes the owner can use)  │   │
│ │ Permissions  ☑ hosts (needed by hosts:read)        [locked]       │   │
│ │              ☑ hosts_create (needed by hosts:write) [locked]      │   │
│ │              ☐ Reach every entity (global scope)                  │   │  offered only if delegable
│ │ Limit to entity [ Application A        ▾ ]  ☐ No limit            │   │  picker shows in-scope entities
│ └───────────────────────────────────────────────────────────────────┘   │
│ ┌ This token will be able to ───────────────────────────────────────┐   │
│ │ • read hosts of Application A and below                           │   │
│ │ • create hosts and change their details there                     │   │
│ │ • nothing else; it expires on 2027-03-18                          │   │
│ └───────────────────────────────────────────────────────────────────┘   │
│ Current password [ •••••••• ]   (Password accounts only — Q5)           │
│                    [ 🔑 Issue ]   [ ✕ Cancel ]                           │  dialog1 / dialog2, §4.4
└─────────────────────────────────────────────────────────────────────────┘
```

- A scope whose required permission the owner lacks is shown disabled with the reason as tooltip,
  not hidden.
- Issue is enabled only when the form is valid; the missing items are listed in its tooltip and
  under the field (`TextBlock.warning`), and the handler re-checks (IX-4 *Validation*). A server
  refusal keeps the dialog open with the input intact and shows the server's sentence.
- Not a wizard: the three sections are visible together and resolve live; IX-5 E is for flows that
  cannot fit one screen.

### Secret dialog (utility, 560×auto, `LockSize`)

```
┌ Copy your token now ─────────────────────────────────────────────┐
│ ⚠ This is the only time NetRisk shows this token. It is stored   │  formCard caution + warning2
│   as a hash and cannot be shown again. If you lose it, rotate it. │
│ ┌───────────────────────────────────────────────────────────────┐ │
│ │ nrk_3f9c1a2b4d5e6f70_2Vt…                                     │ │  SelectableTextBlock.tokenSecret
│ └───────────────────────────────────────────────────────────────┘ │
│ [ 📋 Copy ]  Copied. The clipboard is cleared in 60 seconds.      │  type2
│ ☐ I have stored this token in a safe place                        │
│                          [ ✔ Done ]                                │  dialog1, enabled by the box
└──────────────────────────────────────────────────────────────────┘
```

- Opens with focus on Copy. Esc or the window's close before the box is ticked asks
  `ApiTokenCloseWithoutAckMSG` (Yes/No): the token works either way, but cannot be shown again.
- The clipboard is cleared after 60 seconds **only if it still holds the secret** (best effort; a
  clipboard manager may already have copied it — residual).
- The secret lives only in the dialog's view-model and is dropped on close. A .NET string cannot be
  zeroed; that is accepted and stated.
- Single action (Done) — the IX-3 view-mode variant; there is nothing to cancel once a token exists.

### Confirmations

- Revoke: `ApiTokenRevokeConfirmMSG` — *Revoke "{name}"? Every system using it is refused at once.
  This cannot be undone.*
- Rotate: `ApiTokenRotateConfirmMSG` — *Rotate "{name}"? A new token with the same access is issued.
  The current one keeps working until {time} and is then refused.* → then the secret dialog.

### Accessibility

Every icon-only button has `ToolTip.Tip` and `AutomationProperties.Name` bound to the same `Str*`;
explicit `TabIndex` chains, `IsDefault` on Issue and Done, `IsCancel` on Cancel (IX-8); the secret
box is named for screen readers (`ApiTokenSecretLabel`) and is selectable by keyboard; no element
times out or auto-closes; state is never conveyed by colour alone.

### Localisation (all three `Localization*.resx`, bound through `Str*` properties)

Reused: `ApiTokens`, `Name`, `Scopes`, `ExpiresAt`, `LastUsed`, `IssueToken`, `Revoke`, `Reload`,
`Owner`, `Entity`, `Permissions`, `Cancel`, `Close`, `TokenNeedsANameMSG`, `TokenNeedsAScopeMSG`,
`SelectATokenToRevokeMSG`. Rewritten text: `NoApiTokensMSG`, `TokenShownOnceMSG`,
`AdminApiTokensHintMSG`.

New (neutral/en-US · pt-BR):

| Key | English | Português |
|---|---|---|
| `ApiTokenKeyId` | Key id | Id da chave |
| `ApiTokenCreated` | Created | Criado em |
| `ApiTokenState` | State | Situação |
| `ApiTokenStateActive` | Active | Ativo |
| `ApiTokenStateExpiringSoon` | Expires soon | Expira em breve |
| `ApiTokenStateExpired` | Expired | Expirado |
| `ApiTokenStateRevoked` | Revoked | Revogado |
| `ApiTokenStateOwnerDisabled` | Owner disabled | Titular desativado |
| `ApiTokenStateEntityDeleted` | Bound entity deleted | Entidade vinculada excluída |
| `ApiTokenStateLegacy` | Legacy | Legado |
| `ApiTokenStateSystem` | System (plugin sync) | Sistema (sincronização de plugins) |
| `ApiTokenRotate` | Rotate | Rotacionar |
| `ApiTokenIssueTitle` | Issue an API token | Emitir um token de API |
| `ApiTokenSectionToken` | Token | Token |
| `ApiTokenSectionAccess` | Access | Acesso |
| `ApiTokenActsAs` | Acts as | Atua como |
| `ApiTokenBinding` | Limit to entity | Limitar à entidade |
| `ApiTokenNoBinding` | No limit | Sem limite |
| `ApiTokenGlobalScope` | Reach every entity (global scope) | Alcançar todas as entidades (escopo global) |
| `ApiTokenNeededByScopeMSG` | Needed by {0} | Exigida por {0} |
| `ApiTokenScopeUnavailableMSG` | {0} needs the permission {1}, which the owner does not hold | {0} exige a permissão {1}, que o titular não possui |
| `ApiTokenDormantMSG` | Delegated, but the owner no longer holds it: not in effect | Delegada, mas o titular não a possui mais: sem efeito |
| `ApiTokenLegacyMSG` | Legacy token: carries every permission of its owner. Rotate it to choose its permissions. | Token legado: carrega todas as permissões do titular. Rotacione-o para escolher as permissões. |
| `ApiTokenPreviewTitle` | This token will be able to | Este token poderá |
| `ApiTokenPreviewNothingElseMSG` | Nothing else; it expires on {0} | Nada além disso; expira em {0} |
| `ApiTokenExpiryRequiredMSG` | Choose an expiry date | Escolha uma data de expiração |
| `ApiTokenExpiryTooFarMSG` | The expiry must be within {0} days | A expiração deve ocorrer em até {0} dias |
| `ApiTokenCurrentPassword` | Current password | Senha atual |
| `ApiTokenSecretTitle` | Copy your token now | Copie seu token agora |
| `ApiTokenSecretLabel` | API token secret | Segredo do token de API |
| `ApiTokenSecretWarningMSG` | This is the only time NetRisk shows this token. It is stored as a hash and cannot be shown again. If you lose it, rotate it. | Esta é a única vez que o NetRisk mostra este token. Ele é armazenado como hash e não pode ser exibido novamente. Se perdê-lo, rotacione-o. |
| `ApiTokenCopy` | Copy | Copiar |
| `ApiTokenCopiedMSG` | Copied. The clipboard is cleared in 60 seconds. | Copiado. A área de transferência será limpa em 60 segundos. |
| `ApiTokenStoredAck` | I have stored this token in a safe place | Guardei este token em local seguro |
| `ApiTokenDone` | Done | Concluir |
| `ApiTokenCloseWithoutAckMSG` | You have not confirmed that you stored the token. Close anyway? It keeps working, but cannot be shown again. | Você não confirmou que guardou o token. Fechar mesmo assim? Ele continua funcionando, mas não poderá ser exibido novamente. |
| `ApiTokenRevokeConfirmMSG` | Revoke "{0}"? Every system using it is refused at once. This cannot be undone. | Revogar "{0}"? Todo sistema que o usa é recusado imediatamente. Não é possível desfazer. |
| `ApiTokenRotateConfirmMSG` | Rotate "{0}"? A new token with the same access is issued. The current one keeps working until {1} and is then refused. | Rotacionar "{0}"? Um novo token com o mesmo acesso é emitido. O atual continua funcionando até {1} e depois é recusado. |
| `ApiTokenNoPermissionMSG` | Your profile does not allow you to issue API tokens. Ask an administrator for the "Issue my own API tokens" permission. | Seu perfil não permite emitir tokens de API. Peça a um administrador a permissão "Emitir meus próprios tokens de API". |
| `ApiTokenNoMatchMSG` | No token matches these filters. | Nenhum token corresponde a estes filtros. |
| `ApiTokenShowRevoked` | Show revoked | Mostrar revogados |
| `ApiTokenAllOwners` | All owners | Todos os titulares |
| `ApiTokenIssuedBy` | Issued by | Emitido por |
| `ApiTokenReplaces` | Replaces | Substitui |
| `ApiTokenRateLimit` | Requests per minute | Requisições por minuto |
| `ApiTokenLastUsedFrom` | Last used from | Último uso a partir de |
| `ApiTokenNeverUsed` | Never used | Nunca usado |
| `ApiTokenLastUndeclaredRoute` | Last route outside its scopes | Última rota fora dos escopos |
| `ApiTokenSummaryMSG` | {0} tokens · {1} expiring within 14 days | {0} tokens · {1} expirando em até 14 dias |
| `ApiTokenSystemTokenMSG` | The API rotates this token itself | A própria API rotaciona este token |
| `Retry` (if absent) | Retry | Tentar novamente |
| `ApiTokenScopeEntitiesReadDesc` … one per scope (9) | Read entities and their hierarchy, … | Ler entidades e sua hierarquia, … |

The two tests `GUIClient.Tests` already has — a `Localizer["Key"]` with no `.resx` entry, and a
`Classes` token with no style — fail on any key or class missing from this list.

### Style classes

Reused, all defined today: `card`, `formCard`, `formCard caution`, `fieldLabel`, `hint`, `warning`,
`warning2`, `validationSummary`, `header`, `header2`, `toolbar`, `statusBar`, `successIcon`,
`cautionIcon`, `errorIcon`; buttons `operation`, `type2`, `dialog1`, `dialog2`.

New, in `Styles/WindowStyles.axaml`: `SelectableTextBlock.tokenSecret` — the monospace face of
`agentFingerprint` at body size, `NrTextPrimary`, wrapping. No colour literal in any view.

**UI tests:** `GUIClient.UiTests` that touch the Administration window are updated so they compile;
**they are not run** (S54 §3).

---

## Threat model of the new surface

| Threat | Mitigation | Established by | Status |
|---|---|---|---|
| Token theft (CI logs, a CMDB's config) | 256-bit secret, SHA-256 at rest, fixed-time compare, shown once; `nrk_` prefix for secret scanners; expiry required ≤ 180 days; rotation with overlap; immediate revocation; last use and address visible | `ApiTokensService`; `ApiTokensAndGateTest` (secret never stored, wrong secret = unknown, revoked stops at once, expired stops) | partly established; expiry default and ceiling **established** for every token a person asks for, admin, own and rotated (T590): `ApiTokensServiceManagementTest.TestANewTokenAlwaysExpiresWithinTheCeiling`, `TestRotationNeverExtendsTheOldTokensExpiry`; the fresh-proof step (Q5) is not built |
| Privilege escalation through delegation | D3 rules 1, 4, 5 (T584); rules 2–3 against the scope catalogue (T587); live intersection; no role claim | `ApiTokenIssuanceRules`, `ApiTokenAuthenticationHandler.BuildClaims`; `ApiTokensServiceDelegationTest.TestDelegatedMustBeASubsetOfIssuerAndOwner`, `TestGlobalScopeIsDelegableOnlyWhenTheOwnerGrantsIt`; `ApiTokenAuthenticationHandlerTest.TestADelegatedTokenCarriesOnlyTheIntersection`, `TestAPermissionTheOwnerLostIsNotCarried`, `TestADelegatedTokenIsGlobalOnlyWhenGlobalScopeIsDelegated`, `TestADelegatedTokenCarriesNoRoleClaim`; `ApiTokensServiceDelegationTest.TestAPermissionNoChosenScopeUsesIsRefused`, `TestAChosenScopeWhoseRequiredPermissionIsNotDelegatedIsRefused` | rules 1–5 **established** |
| Escalation through a role name (G2) | T582 | `TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim`, `ApiTokenAdminOnlyRefusalTest` | **fixed** (NR-2026-040) |
| Escalation through on-behalf issuance (G3) | D7 *Issue on behalf* | `ApiTokensControllerTest.TestOnBehalfOfAnAdministratorIsRefusedToANonAdministrator`, `ApiTokenOnBehalfPolicyTest` | **fixed** (NR-2026-041) |
| Confused deputy through entity binding (G4, G5) | binding ⊆ issuer ∩ owner at issue, ⊆ owner at each request; `is_entity_bound` fails closed | `ApiTokensServiceDelegationTest` (binding tests, `TestDeletingTheBoundEntityDisablesTheToken`), `ApiTokenAuthenticationHandlerTest.TestABindingOutsideTheOwnersScopeIsRefused`, `TestABoundTokenWhoseEntityIsGoneIsRefused`; `ApiTokenEntityDeletionTests` (MariaDB, run and passing 2026-12-22) | **fixed** (NR-2026-042, NR-2026-043); observed (T594): a binding outside the owner's scope and a missing id both 403 `entity_outside_scope`; deleting the bound entity made the token 401, state *Entity deleted* |
| Scope-less endpoints (G1) | D4 confinement | `ApiTokenScopeConfinementRequirement`; `ApiTokenScopeConfinementTest`, `ApiTokenScopeInventoryTest` | **enforced** for delegated tokens; legacy tokens **open** until `api_tokens_scope_confinement=enforce` (NR-2026-038, Q1); observed (T594): a delegated token 403 on `/Hosts` and `/Entities`, a legacy one allowed with the Warning under `observe` and 403 within a minute of `enforce` |
| A token minting tokens | bare `[RequireApiScope]` on both token controllers | `RequireApiScopeAttribute` (`Scopes.Count == 0`) | **established** for `MyApiTokensController` (T590) by `ApiTokenScopeInventoryTest.TestTheSelfServiceTokenManagementIsClosedToTokens`, seen failing with the attribute removed |
| Mass enumeration | page ≤ 200; per-token rate limit; out-of-scope = 404; `updatedSince` for incremental sync instead of full pulls | `SystemicHostsControllerTest.TestTheListIsScopedFilteredAndPaged`, `TestAHostOutsideTheScopeIsNotFoundLikeAMissingOne`; `SystemicEntitiesControllerTest.TestTheListIsScopedPagedAndClamped`, `TestAnEntityOutsideTheScopeIsNotFoundLikeAMissingOne`; `ApiTokenRateLimitTest` | **established** in tests (T588, T589); observed against a running API (T594): out-of-scope and missing ids both 404, `pageSize=500` answered with `pageSize` 200, a `q` over 100 characters 400, the fourth request of a 3-a-minute token 429 |
| Probing which entity ids exist | scope checked before existence on create | `HostsService.EnsureEntityAssignable` (T282); `SystemicEntitiesControllerTest.TestCreateChecksTheParentsScopeBeforeItsExistence`, `SystemicHostsControllerTest.TestCreateChecksTheEntitysScopeBeforeItsExistence` | **established** |
| PII in host and entity data | allowlisted properties; `person` properties withheld; host `properties` never projected; MAC, IP and host names returned (device identifiers) — listed for the DPO (Q10, Q13) | `SharedServices.DataPolicy.EntityPropertyPolicy` (shared with the desktop, `EntityPropertyPolicyParityTest`); `SystemicEntitiesControllerTest.TestTheDetailScreensPropertiesAndCountsWhatItWithholds`, `TestEveryPropertyOfAPersonIsWithheld`; `SystemicHostsControllerTest.TestPropertiesAreNeverOnTheWire` | **established** server-side; the DPO listing (Q10, Q13) still open |
| Mass assignment | strict DTOs, unknown field = 400 | `SystemicBody`; `SystemicEntitiesControllerTest.TestAnUnknownOrRiskContextFieldIsRefusedAndNothingIsWritten`, `SystemicHostsControllerTest.TestACreateBodyIsReadStrictly` | **established** |
| Lost update between two systems | `If-Match`, 428/412 | `SystemicEtag`; `SystemicEntitiesControllerTest.TestAPatchNeedsTheCurrentEtag`, `SystemicHostsControllerTest.TestAPatchNeedsTheCurrentEtagAndStampsAnEntityChange`, `TestAddingAServiceNeedsTheHostsEtagAndRefusesADuplicate` | **established** for sequential writes; two writes racing between the check and the save are not serialised (no row version); T594 found the first write after a host create and a repeated entity patch refused by their own answer's ETag, fixed (`SystemicWriteRoundTripMariaDbTests`) |
| Denial of service, budget sharing (G6) | per-token limiter | `ApiTokenRateLimitMiddleware`; `ApiTokenRateLimitTest` | **fixed** (NR-2026-044) |
| Audit flood, hash in trail (G7) | throttled `last_used_at`, `SecretHash` excluded | `ApiTokenUseThrottle`, `AuditableContext` audit-neutral last use; `AuditableContextTest.TestATokensLastUseIsNotAudited`, `TestTheTokenHashNeverReachesTheTrail`; `ApiTokensServiceDelegationTest.TestTouchWritesAtMostOncePerMinute` | **fixed** (NR-2026-045) |
| Repudiation | writes recorded as `<login> via api token <keyId>`; issue, rotate, revoke and delegation rows audited with the issuer; owner notified of on-behalf acts | `AgentAttribution.AuditActor`, `ApiTokenClaims`; `ApiTokensService.NotifyOwnerAsync` | **established** in tests (T591): `AgentAttributionTest.TestATokenRequestIsRecordedViaItsKeyId` (an `X-NetRisk-Agent` header on a token request is ignored), `ApiTokenAuthenticationHandlerTest.TestATokensWritesAreRecordedAsItsOwnerViaItsKeyId`, `ApiTokensServiceManagementTest.TestAnOwnerIsToldWhenSomebodyElseActsOnTheirToken`; the trail is in the production database, not a separate insert-only instance |
| Decision routes under a person's name | out of scope; confinement makes them unreachable to delegated tokens since none declares a scope | THREAT_MODEL §4 (S53 §11) | remains open for legacy tokens until enforcement |

---

## Tests the implementation needs

Every security fix lands with a regression test **seen failing on the pre-fix code** (CLAUDE.md
Track 7); the red run is recorded in the task's note.

**API.Tests** (`BaseControllerTest`, `ResolveController<T>(configure)`, an `InMemoryDalService` with
its own database name per class; seed `User`, `Entity`, `Role` principals because a required
navigation inner-joins):

- `Security/ApiTokenAuthenticationHandlerTest` — G2, G4, G5 (bound but `entity_id` null), delegated
  intersection, dormant key, global only when delegated, legacy token unchanged apart from the role
  claim.
- `Security/ApiTokenScopeConfinementTest` — modelled on `PluginSyncTokenConfinementTest`: delegated
  token refused on an undeclared action; legacy token allowed and logged in `observe`, refused in
  `enforce`; human unaffected; fails closed without a request; every policy carries the requirement;
  through the pipeline.
- `Security/ApiTokenScopeInventoryTest` — every action declaring a scope names one in the catalogue;
  every `/Systemic/v1` action declares exactly its scope and its permission; both token controllers
  are closed to tokens; no action declares `risks:read` (pinned until Q3 is decided).
- `Security/ApiTokenAdminOnlyRefusalTest` — pipeline: token of a seeded `Administrator`-role user →
  403 on `PUT /Users/{id}/permissions`.
- `Security/ApiTokenRateLimitTest` — 429 with `Retry-After` per token; the owner's own session is not
  throttled by it.
- `Security/ControllerAuthorizationInventoryTest` — passes unchanged (no new `[AllowAnonymous]`).
- `APITests/SystemicEntitiesControllerTest`, `APITests/SystemicHostsControllerTest` — page clamp,
  404 out of scope = missing, 403 before existence on create, 400 unknown field, 428/412, person
  properties withheld and counted, risk-context fields refused, `properties` absent from every DTO
  (reflection), finding counts withheld without `vulnerabilities:read`, 409 on an in-scope duplicate
  only.
- `APITests/ApiTokensControllerTest`, `APITests/MyApiTokensControllerTest` — on-behalf guardrails,
  unknown owner 400 (not 500), rotate overlap and link, revoke reason, view never has `SecretHash`,
  an older desktop's body gets the required set and default expiry, another user's id 404,
  `actsAsUserId` on `mine` 400, too many tokens 409.

**ServerServices.Tests** (`InMemoryServiceTestBase`):

- `Track3/ApiTokensServiceDelegationTest` — D3 rules, D7 expiry, binding checks before existence,
  rotation, `TestTouchWritesAtMostOncePerMinute`.
- `Systemic/SystemicEntityProjectionTest` — the moved policy screens as before
  (`EntityPropertyPolicyParityTest`: the desktop's agent tools and the API share one list).
- `Systemic/ApiTokenScopeCatalogTest` — every scope has a description key and required keys; `Parse`
  and `Unknown` unchanged (`TestScopeParsingDropsUnknownNames` still green).
- Sieve/paging tests assert both the page and the total (`AI_TESTING_INSTRUCTIONS.md`).

**DAL.IntegrationTests** (Docker, `Category=Integration`):

- `ApiTokenEntityDeletionTests` (G5), `ApiTokenPermissionCascadeTests` (deleting a permission
  narrows the token), and version 139 through the existing schema-upgrade suites.
- `AuditableContextTest.TestTheTokenHashNeverReachesTheTrail` (G7) where the in-memory provider
  cannot show it.

**ClientServices.Tests:** `ApiTokenRestServiceTest` — routes, bodies, and error messages naming the
route and status (`FindingsAdminRestServiceErrorTest` pattern).

**GUIClient.Tests** (does not reference `GUIClient`; the logic lives in `GUIClient/Tools/ApiTokens/*.cs`
and is compiled in by a new `<Compile Include>`): `ApiTokenIssueFormTest` (validation, locked
required keys, expiry ceiling), `ApiTokenStatePresentationTest` (state → icon class + key),
`ApiTokenDelegationPreviewTest` (the "will be able to" lines), `SecretClipboardPolicyTest` (cleared
only when unchanged). The localisation and style-class tests cover the new keys and class.

**Packaging.Tests:** `UiStandardLinterTest` keeps the view tree at zero.

**Not run:** `GUIClient.UiTests` (S54 §3) — updated to compile only.

---

## Rollout and backward compatibility

1. **Version 139** (T581) — additive. Every existing token becomes legacy (`inherits_user_permissions
   = 1`), bound tokens get `is_entity_bound = 1`; nothing changes at runtime yet.
2. **Gap fixes** (T582, T583) — deliberate behaviour changes, each with a release note: no token
   carries a role claim (a legacy token that relied on `RequireAdminOnly` stops working — that is the
   fix); a binding outside the owner's scope or to a deleted entity is refused (Q2 for legacy).
3. **Delegation and confinement** (T584, T585) — delegated tokens enforced from the first one; legacy
   tokens observed. `docs/ci` recipes use only routes that declare their scopes, so documented CI use
   is unaffected even under enforcement; the console `ci gate` reads the database, not the API.
4. **Rate limit and last use** (T586) — a legacy token without a per-token value gets the default
   120/min, a reduction from the shared 1000/min; the release note says how to raise it.
5. **Scopes and endpoints** (T587–T589) — new routes only.
6. **Screens** (T590, T592) — older desktops keep working against the new API: `GET /ApiTokens/scopes`
   is unchanged, `ApiTokenView` only gains fields, and `POST /ApiTokens` without `permissions` or
   `expiresAt` still issues (with the required set and the default lifetime).
7. **Enforcement for legacy tokens** — the product owner sets `api_tokens_scope_confinement =
   enforce` after at least one minor release in `observe`, with the logged routes reviewed (Q1).

The plugin-sync token stays confined by T406; its provisioner issues a delegated token
(`plugins_sync` only) at its next rotation. A downgrade to an API older than 139 is not supported
(new columns); an older API reading new scopes would drop them (`Parse`), narrowing tokens.

## Documentation updates

Delivered by T593 (paths differ from the plan where noted):

- `docs/ci/README.md` keeps the CI recipes and points to the new guides. The integrator guide is
  [`docs/product-guides/systemic-api.md`](../product-guides/systemic-api.md), not
  `docs/integrations/` (no such directory exists); the operator guide is
  [`docs/product-guides/api-tokens.md`](../product-guides/api-tokens.md).
- `docs/security/FINDINGS.md` — G2–G7 as NR entries (T580), with T594's observations.
- `docs/security/THREAT_MODEL.md` — the API-token rows in §4; `docs/security/SECRETS.md` — token
  rotation with overlap.
- `docs/features/README.md` — index entry.
- The two screens are described in the operator guide, not in `docs/product-guides/usage`.
- The change document: [`docs/security/changes/S77-api-sistemica-e-tokens-documento-de-mudanca.md`](../security/changes/S77-api-sistemica-e-tokens-documento-de-mudanca.md).

## Changelog entries (to add under `[Unreleased]` as each task ships)

- Security: Stop API tokens from carrying a role claim, so no token passes an administrator-only route (T582, S77)
- Security: Refuse to issue an API token on behalf of an unknown or more privileged user or bound outside the issuer's or the owner's scope, and refuse a bound token whose entity was deleted or lies outside its owner's scope (T583, S77)
- Added: Let an API token carry only the permissions it is given, never more than its owner holds now (T584, S77)
- Security: Confine every new API token to the actions that declare one of its scopes and log where older tokens reach beyond theirs (T585, S77)
- Security: Enforce each API token's own rate limit and record its last use at most once a minute (T586, S77)
- Added: Add the `entities:read`, `entities:write`, `hosts:read` and `hosts:write` API token scopes (T587, S77)
- Added: Add `/Systemic/v1/Entities` and `/Systemic/v1/Hosts` for other systems to read and update entities and hosts in their token's scope (T588, T589, S77)
- Added: Let a user with the new `api_tokens_own` permission issue, rotate and revoke their own API tokens (T590, S77)
- Changed: Show every API token with its owner, permissions, entity and state, and issue, rotate and revoke from dialogs with a one-time secret window (T592, S77)

## Security and corporate-norm conformity

- **Conforms:** a single authentication point (the existing schemes); authorization checked on the
  server for every request and per object (entity scope, 404 out of scope); least privilege per
  credential (scopes, delegation, binding, confinement); the token stored as a one-way hash, never
  logged (only its id and key id); credentials expire within 6 months by default; strict input
  schemas with size limits; errors logged, not shown; issuance, rotation, revocation and delegation
  recorded; every integration write attributed to the token.
- **Interpretation to be confirmed by the security team:** the G-002 rule *authorize by profile, never by user
  directly* — a token's delegation is a per-credential **narrowing** of what its owner's profile
  already grants, never a grant; self-service issuance is itself granted by profile
  (`api_tokens_own`).
- **Pending human approval (cannot be closed here):** security-team approval of the systemic API as an
  integration mechanism (every integration); security-team verification before production; the
  change to a basic security component (authentication and permissioning) needs the security team's review;
  DPO review of the host and entity fields returned (Q10, Q13).
- **Information gaps:** MFA on credential creation (NRM §5.3.1) — the product has no step-up for a
  single action (S60 *Out of scope*), so Q5's password re-proof is a partial answer; the annual
  rotation exception needs all seven conditions (no interactive use, vault-held, 24+ characters,
  minimal scope, network allow-list, every use audited, inventory) — the network allow-list exists
  since T596 (database version 142, optional per token, so the exception holds only for a token
  issued with one); the audit trail lives in the production database, not a separate insert-only
  instance (a product-wide gap, not introduced here).
- **Blocking rule:** G2 and G3 are provisionally high. Under NRM §5.3.7 the new scopes (T587 onward)
  must not ship while they are open.

---

## Open questions (with the recommended answer)

1. **When are legacy tokens confined?** Recommend: `observe` for one minor release, review the logged
   routes, then `enforce`. Alternative: enforce at once (breaks unknown integrations silently).
2. **Do the binding fixes (G4) apply to legacy tokens too?** Recommend: yes — a binding outside the
   owner's scope is an escalation, not a semantic to preserve; release-noted.
3. **What happens to `risks:read`?** Recommend: stop offering it at issuance now (the catalogue flags
   it), keep parsing it, and declare it in a later systemic-risks spec. Alternative: declare it on
   today's `GET /Risks…` actions, which return EF entities.
4. **Entity reads stricter than the desktop?** Recommend: yes, filter the entity map by the token's
   scope. Alternative: the whole map, as people see it (an external system would learn the
   organisation's whole structure from any token).
5. **Step-up at issue and rotate?** Recommend: current password for Password accounts now; key and
   SAML accounts without step-up until a step-up mechanism exists; security team to accept the gap.
6. **Lifetime ceiling?** Recommend: 180 days, configurable up to 365 only with the norm exception
   record.
7. **Who manages everyone's tokens?** Recommend: keep `configuration`, closing G3 by rule.
   Alternative: a new `api_tokens_admin` key.
8. **May a non-administrator `configuration` holder issue on behalf at all?** Recommend: yes, under
   the subset rules, never for an administrator owner. Alternative: administrators only.
9. **A non-interactive service-account user type?** Recommend: a follow-up spec; it is what the norm
   annual exception's first condition needs.
10. **`last_used_ip` is personal data when the owner is a person.** Recommend: keep only the last
    value, show it to the owner and `configuration` holders, add it to the data catalogue; DPO to
    confirm.
11. **Deletes through the systemic API?** Recommend: no in v1.
12. **Expiry reminders?** Recommend: the *Expires soon* state now; an in-app message 14 days before
    expiry as backlog T595.
13. **Person entities?** Recommend: summaries (id, type, name) only, every property withheld until the
    DPO review — the desktop agent policy's switch, applied server-side.
14. **Per-token network allow-list?** Recommend: backlog T596; it is norm condition 5 and the cheapest
    theft mitigation for a fixed CMDB host. Delivered by T596 in M110 (S82 D9): optional, at most 20
    addresses or CIDR ranges, a refusal is 401 like any invalid token; operator procedure in
    [API tokens §9](../product-guides/api-tokens.md#9-allowed-client-networks).

## Implementation tasks (M90)

T580 register the gaps · T581 database version 139 · T582 no role claim on tokens (G2) · T583
issue-time owner and binding checks, request-time binding checks, fail-closed deletion (G3, G4,
G5; until T584 the on-behalf rule is "the owner's keys ⊆ the issuer's, never an administrator owner
for a non-administrator issuer") · T584 delegated permissions ·
T585 confinement and inventory (G1) · T586 per-token rate limit and throttled last use (G6, G7) ·
T587 scopes and catalogue · T588 `/Systemic/v1/Entities` and the shared property policy · T589
`/Systemic/v1/Hosts` and `Whoami` · T590 token management endpoints · T591 attribution and owner
notices · T592 desktop screens · T593 documentation, change document and security team items · T594 runtime
observation. Backlog: T595 expiry reminders, T596 per-token network allow-list (delivered in M110). Details in
[ROADMAP.md](../../ROADMAP.md), Track 4.
