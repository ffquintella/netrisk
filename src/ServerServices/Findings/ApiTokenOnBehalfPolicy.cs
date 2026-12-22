using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Security;
using ServerServices.Services;

namespace ServerServices.Findings;

/// <summary>
/// Who may issue an API token acting as whom (T583's on-behalf part, S77 G3). A token carries its owner's permission
/// keys and entity scope, so an issuer may name only an owner who holds nothing the issuer does not: an enabled user, not
/// an administrator (unless the issuer is one), with permission keys and entity scope inside the issuer's.
/// </summary>
public static class ApiTokenOnBehalfPolicy
{
    /// <summary>The role names <c>AdminClaims.IsAdministrator</c> (<c>RequireAdminOnly</c>) accepts as a role claim.</summary>
    private static readonly string[] AdministratorRoleNames = ["Administrator", "Admin"];

    /// <summary>
    /// The decision for <paramref name="issuerId"/> issuing a token that acts as <paramref name="ownerId"/>. Reads the live
    /// rows outside any entity scope: the issuer's own scope must not hide an owner's assignment and so make them look
    /// narrower than they are.
    /// </summary>
    public static async Task<ApiTokenOnBehalfDecision> EvaluateAsync(IDalService dal, int issuerId, int ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dal);
        if (issuerId == ownerId) return ApiTokenOnBehalfDecision.Allowed;

        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);

        var owner = await LoadAsync(db, ownerId, cancellationToken);
        if (owner is null || owner.User.Enabled != true) return ApiTokenOnBehalfDecision.OwnerUnavailable;

        // The issuer is the authenticated caller; a row that vanished in between fails, never reads as an administrator.
        var issuer = await LoadAsync(db, issuerId, cancellationToken)
                     ?? throw new UserNotFoundException("The issuing user was not found");

        if (issuer.ActsAsAdministrator) return ApiTokenOnBehalfDecision.Allowed;
        if (owner.IsAdministrator) return ApiTokenOnBehalfDecision.OwnerIsAdministrator;

        if (owner.PermissionKeys.Except(issuer.PermissionKeys, StringComparer.Ordinal).Any())
            return ApiTokenOnBehalfDecision.OwnerHoldsPermissionIssuerLacks;

        if (issuer.GrantsGlobalScope) return ApiTokenOnBehalfDecision.Allowed;
        if (owner.GrantsGlobalScope) return ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer;
        if (owner.EntityIds.Count == 0) return ApiTokenOnBehalfDecision.Allowed;

        var issuerScope = dal.GetEntityTree().ScopeFor(issuer.EntityIds);
        return owner.EntityIds.All(id => issuerScope.Allows(id))
            ? ApiTokenOnBehalfDecision.Allowed
            : ApiTokenOnBehalfDecision.OwnerScopeWiderThanIssuer;
    }

    internal sealed record Party(User User, Role? Role, IReadOnlyList<string> PermissionKeys, IReadOnlyList<int> EntityIds)
    {
        private bool HasAdministratorRoleName =>
            Role is not null && AdministratorRoleNames.Contains(Role.Name, StringComparer.Ordinal);

        /// <summary>
        /// As an issuer: what gives an interactive session administrator rights — the admin flag (the <c>Admin</c> role
        /// claim) or a role name <c>RequireAdminOnly</c> accepts. A role's own admin flag alone grants neither.
        /// </summary>
        public bool ActsAsAdministrator => User.Admin || HasAdministratorRoleName;

        /// <summary>As an owner, the broader reading: also a role flagged admin, as <c>SignInGate</c> counts one.</summary>
        public bool IsAdministrator => ActsAsAdministrator || Role?.Admin == true;

        public bool GrantsGlobalScope => EntityScopeClaims.GrantsGlobalScope(User.Admin, PermissionKeys);
    }

    /// <summary>The user, the role, the keys (as <see cref="PrincipalResolver"/> merges them) and the active assignments.</summary>
    internal static async Task<Party?> LoadAsync(AuditableContext db, int userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.Value == userId, cancellationToken);
        if (user is null) return null;

        Role? role = null;
        IEnumerable<string> rolePermissions = [];
        if (user.RoleId != 0)
        {
            role = await db.Roles.AsNoTracking().Include(r => r.Permissions)
                .FirstOrDefaultAsync(r => r.Value == user.RoleId, cancellationToken);
            // Only a positive role ever contributes permissions, as in PrincipalResolver.
            if (role is not null && user.RoleId > 0) rolePermissions = role.Permissions.Select(p => p.Key);
        }

        var keys = PrincipalSnapshot.MergePermissions(rolePermissions, user.Permissions.Select(p => p.Key))
            .Where(k => !string.IsNullOrEmpty(k)).ToList();

        var entityIds = await db.UserEntityRoles.AsNoTracking()
            .Where(a => a.UserId == userId && a.RevokedAt == null)
            .Select(a => a.EntityId)
            .ToListAsync(cancellationToken);

        return new Party(user, role, keys, entityIds);
    }
}
