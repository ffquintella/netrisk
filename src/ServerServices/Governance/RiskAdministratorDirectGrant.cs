using Microsoft.EntityFrameworkCore;
using Model.Entities;
using ServerServices.Services;

namespace ServerServices.Governance;

/// <summary>
/// T496 (S66): the one rule for holding <c>risk_administrator</c> — a direct grant (<c>permission_to_user</c>) to an
/// enabled user, read from the database now. Not the token's claims (cached), not a role, not the admin flag. Used by
/// the close (<c>RisksService.HoldsRiskAdministratorAsync</c>) and by the signed-in user's own info, so the desktop
/// offers the override exactly when the server would honour it.
/// </summary>
public static class RiskAdministratorDirectGrant
{
    public static async Task<bool> HeldAsync(IDalService dalService, int userId)
    {
        ArgumentNullException.ThrowIfNull(dalService);
        await using var db = dalService.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.Users.AsNoTracking()
            .Where(u => u.Value == userId && u.Enabled == true)
            .SelectMany(u => u.Permissions)
            .AnyAsync(p => p.Key == RiskAdministratorPermission.PermissionKey);
    }
}
