using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Entities;

namespace GUIClient.Tools;

/// <summary>
/// How the user editor grants <c>risk_administrator</c> (T496, S66): out of every bulk-selectable list, and in through a
/// switch of its own beside "Administrador". Only to a user: a role's grant does not count on the server, so the role
/// editor never lists it and a role save drops it. The <see cref="ExceptionalPublishGrant"/> pattern. The API decides.
/// </summary>
public static class RiskAdministratorGrant
{
    /// <summary>What a bulk-selectable permission list shows: every permission but the key, in order.</summary>
    public static List<Permission> Selectable(IEnumerable<Permission> all) =>
        all.Where(p => RiskAdministratorPermission.IsBulkGrantable(p.Key)).ToList();

    /// <summary>The key's permission among <paramref name="all"/>, or null on a server that has not seeded it.</summary>
    public static Permission? Find(IEnumerable<Permission> all) =>
        all.FirstOrDefault(p => RiskAdministratorPermission.IsRiskAdministrator(p.Key));

    /// <summary>Whether a user's stored grants hold it: what the switch shows when a user is loaded.</summary>
    public static bool IsGranted(IEnumerable<string?>? keys) => keys?.Any(RiskAdministratorPermission.IsRiskAdministrator) ?? false;

    /// <summary>A user save: the list's choice — never the key by way of it — plus the key when its switch is on.</summary>
    public static List<Permission?> Compose(IEnumerable<Permission?> selected, Permission? key, bool granted)
    {
        var result = selected.Where(p => p is not null && !RiskAdministratorPermission.IsRiskAdministrator(p.Key)).ToList();
        if (granted && key is not null) result.Add(key);
        return result;
    }

    /// <summary>A role save: the keys the list chose, never this one — a role's grant would not count anyway.</summary>
    public static List<string> ForRole(IEnumerable<string> selectedKeys) =>
        selectedKeys.Where(k => !RiskAdministratorPermission.IsRiskAdministrator(k)).ToList();
}
