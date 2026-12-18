using Microsoft.EntityFrameworkCore;
using Model.RiskIndex;
using ServerServices.Interfaces;
using ServerServices.RiskIndex.Read;
using ServerServices.Services;

namespace ServerServices.RiskIndex.Profiles;

/// <summary>
/// The committee's actions — approving, suspending, publishing, attaching the minutes — need the permission itself, read
/// from the database (role ∪ direct grants, <c>PermissionsService.GetUserPermissionsAsync</c>), never the token's claims nor
/// the administrator flag, which passes every policy attribute (S40 §6.4, §11.1, §11.4).
/// </summary>
internal static class RiskIndexExplicitPermission
{
    public static async Task<IReadOnlyList<string>> ReadAsync(IDalService dalService, IPermissionsService permissions, int userId,
        CancellationToken ct)
    {
        await using var db = dalService.GetContext();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == userId, ct);
        return user is null ? [] : await permissions.GetUserPermissionsAsync(user);
    }

    public static async Task RequireAsync(IDalService dalService, IPermissionsService permissions, int userId, string permission,
        CancellationToken ct)
    {
        if ((await ReadAsync(dalService, permissions, userId, ct)).Contains(permission)) return;
        throw RiskIndexException.Forbidden(RiskIndexErrors.ApproverPermissionNotExplicit,
            $"{permission} must be granted to you, not only implied by the administrator flag.");
    }

    /// <summary>
    /// Whether <paramref name="permission"/> is granted to the user directly (<c>permission_to_user</c>), read from the
    /// database: a role's grant, the administrator flag and the token's claims do not count (S40 §11.4.1; T463).
    /// </summary>
    public static async Task<bool> HeldDirectlyAsync(IDalService dalService, int userId, string permission, CancellationToken ct)
    {
        await using var db = dalService.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.Users.AsNoTracking().Where(u => u.Value == userId)
            .SelectMany(u => u.Permissions).AnyAsync(p => p.Key == permission, ct);
    }
}
