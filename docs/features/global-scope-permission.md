# Global scope without administration (`global_scope`)

> Spec S58 · Task T410 · Milestone M68 · Database version 119

## What

`global_scope` is a permission. A user who holds it, through their role or granted to them directly,
gets **global entity scope**. That is exactly the scope an administrator gets: every entity, the records
whose `entity_id` is null, and the writes that require unrestricted scope. The user does **not** become an
administrator.

| | Administrator (`users.admin`) | Holder of `global_scope` | Anyone else |
|---|---|---|---|
| `scope=global` claim | yes | yes | no |
| `Admin` role claim | yes | **no** | no |
| Reads | every entity and the rows with no entity | every entity and the rows with no entity | their entities' subtrees; `DenyAll` with no assignment |
| Writes that need unrestricted scope (continuity, risk context, root entities, vendor mappings, data catalogue, ICR approval evidence, …) | yes | yes, if they also hold that write's own permission | refused |
| `RequireAdminOnly` actions (users, roles, permissions, …) | yes | **refused** | refused |
| `[PermissionAuthorize(x)]` without holding `x` | admitted (Admin bypass) | **refused** | refused |

## Why

The entity scope used to be global only for the `users.admin` flag. A non-administrator with no
`user_entity_roles` row read `EntityScope.DenyAll`, and every scoped user missed the records with no entity.
In production that was 67 of 116 risks. A user such as a risk manager, who must see the whole
organisation, had to be made an administrator to see them, with every administration power that comes
with it. Global visibility should not depend on being an administrator.

## How it works

- **One rule.** `EntityScopeClaims.GrantsGlobalScope(isAdmin, permissionKeys)` returns true for the
  admin flag or `global_scope`. `EntityScopeClaims.ForUser` turns it into claims: one `entity_id` per
  assignment, then `scope=global`, and never the `Admin` role claim. The JWT, Basic and API-token handlers
  all call it, and `UserEntityScopeResolver` (work a job runs on a user's behalf) applies the same rule.
  `DalService.GetCurrentEntityScope` and every query filter already read `scope=global`, so nothing
  downstream changed.
- **API tokens.** A token never carries more than its user. A token that is **not bound to an entity**
  carries its user's scope, so it carries `scope=global` when the user holds `global_scope`, as an
  administrator's unbound token always has. A token **bound to an entity** stays bound to that entity and
  never gets `scope=global`. No token gets the `Admin` role.
- **SCIM.** The SCIM principal is a provisioning token, not a user. It carries the `Scim` role and no
  permissions, so it never gets global scope. SCIM can move a user into a role that holds `global_scope`.
  That move is a role-membership change and is recorded (below).
- **Seed.** `Data/119.sql` inserts the permission by its natural key with `INSERT IGNORE`. It is granted
  to nobody. `Structure/119.sql` is empty.
- **Desktop.** Administration > Users. On the **Users** tab, a check box under the permission list
  (*"Global scope: sees and writes across every entity"*). On the **Profiles** tab, a check box under the
  role's permission transfer list. The permission is not in either list. "Select all", a range selection
  or moving several entries at once therefore cannot grant it. This is the same pattern as the
  third-line marker (`GlobalScopeGrant`, `Track9ThirdLineMarker`). The console's first-administrator bulk
  grant leaves it out too.

## Threat model

**Who can grant it.** Only a caller in the `RequireAdminOnly` audience can grant it: the `Admin` role
claim or the `Administrator` role. Every route that writes a role's or a user's permissions carries that
policy (`PUT /Users/{id}/permissions`, `PUT /Users/{id}/with-permissions`, `POST /Users`,
`PUT /Roles/{id}/Permissions`). A holder of `global_scope` is refused by all of them, so it cannot grant
itself anything.

**What it grants.** Visibility and write reach across entities. It grants no other permission. The holder
still needs `riskmanagement` to read risks, `entity_risk_context` to change risk context, and so on.

**Audit.** `global_scope` is a watched permission of `PermissionGrantRecorder`. Every grant or revoke to
a role or user, and every move into a role, writes an insert-only `permission_grant_events` row in the
same save, naming the actor.

**Abuse cases and their answers:**

| Case | Answer |
|---|---|
| A bulk "select all" quietly widens a user to the whole organisation | Not in any bulk-selectable list; its own check box only |
| A holder grants itself administration, or grants `global_scope` to others | Every permission and role write is `RequireAdminOnly`, which a holder fails |
| A holder passes a permission check through an Admin bypass | The bypass reads the `Admin` role claim, which a holder never carries |
| A pipeline token bound to one team is widened by its owner's `global_scope` | An entity binding overrides the user's scope; never `scope=global` |
| A demoted administrator stays global through a direct grant from the console's bulk grant | That bulk grant leaves it out |
| A grant is made and nobody can tell who made it | `permission_grant_events`, insert-only |
| The cache keeps an old scope after a revocation | Every permission or role save drops the principal cache synchronously; the next request is rebuilt |

**Residual risk.** A grant made directly in SQL or from another API instance is seen when the principal
cache entry expires (`Security:PrincipalCacheSeconds`, 30 s by default). This is the same for every
permission. Making MFA mandatory on permission changes (NRM §5.3.1) is the security team's decision. It is not
done here.

## Evidence

| Claim | Test |
|---|---|
| A non-administrator holding it, through the role or directly, reads every entity and the rows with no entity | `ServerServices.Tests/Security/GlobalScopePermissionTest.TestANonAdministratorHoldingGlobalScopeReadsEveryEntityAndTheRowsWithNoEntity` |
| Without it nothing changes (`DenyAll`, subtree, administrator) | `GlobalScopePermissionTest.TestANonAdministratorWithoutItAndWithNoEntityStillReadsNothing`, `…TestAScopedNonAdministratorStillReadsOnlyTheirEntity`, `…TestAnAdministratorIsUnchanged` |
| Global writes are admitted (root entity, risk context) | `GlobalScopePermissionTest.TestAGlobalWriteRefusedToAScopedUserIsAllowedToAHolderOfGlobalScope`, `…TestTheRiskContextPolicyAdmitsAHolderOfGlobalScope` |
| Jobs run on a user's behalf follow the same rule | `GlobalScopePermissionTest.TestTheResolverGivesAHolderOfGlobalScopeTheUnrestrictedScope` |
| JWT and Basic issue `scope=global` and never `Admin` | `API.Tests/Security/AuthenticationHandlerPrincipalCacheTest.TestJwtAndBasicIssueGlobalScopeToANonAdministratorHoldingThePermission`, `…TestWithoutThePermissionNoGlobalScopeIsIssued` |
| Grant and revoke apply on the next request through the desktop's save paths | `AuthenticationHandlerPrincipalCacheTest.TestGrantingGlobalScopeToARoleAppliesOnTheNextRequestAndRevokingItRemovesIt`, `…TestGrantingGlobalScopeToAUserThroughTheDesktopSavesAppliesOnTheNextRequest`, `…TestThePermissionListTheEditorsReadOffersGlobalScope` |
| API tokens: unbound inherits, bound never | `API.Tests/Security/ApiTokenAuthenticationHandlerTest.TestAnUnboundTokenOfAGlobalScopeHolderCarriesGlobalScopeButNotAdmin`, `…TestATokenBoundToAnEntityNeverCarriesGlobalScope` |
| Admin-only actions refuse it, and there is no Admin bypass | `API.Tests/Security/GlobalScopeAdminOnlyTest` |
| Grants are recorded | `ServerServices.Tests/ContextTests/PermissionGrantRecorderTest.TestAGlobalScopeGrantAndRevocationAreRecordedForRolesAndUsers` |
| Seeded once, by key, to nobody | `ConsoleClient.Tests/DB/GlobalScopePermissionSeedTest`, `SchemaUpgradeIdempotenceTest` |
| No bulk grant includes it | `GUIClient.Tests/Tools/GlobalScopeGrantTest`, `ConsoleClient.Tests/Commands/UserCommandPermissionsTest.TestAnAdministratorIsNotGivenGlobalScopeByTheBulkGrant` |
