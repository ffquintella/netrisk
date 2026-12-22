using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using Model.Entities;

namespace ServerServices.Security;

/// <summary>
/// How a principal's claims state its entity scope — read in one place, so the context's scope
/// (<c>DalService.GetCurrentEntityScope</c>) and the explicit-principal filter
/// (<c>EntityScopeExtensions.ApplyEntityScope</c>) cannot drift apart.
/// </summary>
public static class EntityScopeClaims
{
    /// <summary>One claim per entity the principal is assigned to (the JWT, Basic and API-token handlers).</summary>
    public const string EntityIdClaim = "entity_id";

    /// <summary>
    /// Unrestricted: the <c>Admin</c> role, or <c>scope=global</c> — which the handlers issue by
    /// <see cref="GrantsGlobalScope"/> and the job host's principal carries (T237). Global still means every entity.
    /// </summary>
    public static bool IsUnrestricted(ClaimsPrincipal user) =>
        user.HasClaim("scope", "global") || user.IsInRole("Admin");

    /// <summary>
    /// Whether a principal that acts as a user is issued <c>scope=global</c>: the user's admin flag, or the
    /// <see cref="GlobalScopePermission.PermissionKey"/> permission through the role or granted directly (T410, S58).
    /// The one rule the JWT, Basic and API-token handlers and <c>UserEntityScopeResolver</c> apply.
    /// </summary>
    public static bool GrantsGlobalScope(bool isAdmin, IEnumerable<string?> permissionKeys) =>
        isAdmin || permissionKeys.Any(GlobalScopePermission.IsGlobalScope);

    /// <summary>
    /// The entity-scope claims of a principal that acts as a user: one <c>entity_id</c> per assignment, in order, then
    /// <c>scope=global</c> when <see cref="GrantsGlobalScope"/> says so. Never the <c>Admin</c> role claim.
    /// </summary>
    public static IEnumerable<Claim> ForUser(bool isAdmin, IReadOnlyCollection<string?> permissionKeys,
        IEnumerable<int> entityIds) =>
        For(GrantsGlobalScope(isAdmin, permissionKeys), entityIds);

    /// <summary>
    /// The same claims when whether the principal is global is decided by another rule: a delegated API token, global
    /// only when <c>global_scope</c> was delegated and its owner grants global scope (S77 D3 rule 4).
    /// </summary>
    public static IEnumerable<Claim> For(bool global, IEnumerable<int> entityIds)
    {
        foreach (var entityId in entityIds)
            yield return new Claim(EntityIdClaim, entityId.ToString(CultureInfo.InvariantCulture));

        if (global)
            yield return new Claim(BackgroundServiceHttpContextAccessor.ScopeClaimType,
                BackgroundServiceHttpContextAccessor.GlobalScope);
    }

    /// <summary>The entities the claims name, without their descendants. Unparseable values are ignored.</summary>
    public static IReadOnlyList<int> ClaimedEntityIds(ClaimsPrincipal user) =>
        user.Claims
            .Where(c => c.Type == EntityIdClaim)
            .Select(c => int.TryParse(c.Value, out var id) ? (int?)id : null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
}
