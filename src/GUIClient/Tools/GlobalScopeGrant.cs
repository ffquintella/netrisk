using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Entities;

namespace GUIClient.Tools;

/// <summary>
/// How the user and role permission editors grant <c>global_scope</c> (T410, S58): out of every bulk-selectable list,
/// where "select all", a range or a multi-item move would sweep it up, and in through a labelled check box of its own.
/// The <see cref="Track9.Track9ThirdLineMarker"/> pattern. For showing and saving only; the API decides.
/// </summary>
public static class GlobalScopeGrant
{
    /// <summary>What a bulk-selectable permission list shows: every permission but <c>global_scope</c>, in order.</summary>
    public static List<Permission> Selectable(IEnumerable<Permission> all) =>
        all.Where(p => GlobalScopePermission.IsBulkGrantable(p.Key)).ToList();

    /// <summary>The <c>global_scope</c> permission among <paramref name="all"/>, or null on a server that has not seeded it.</summary>
    public static Permission? Find(IEnumerable<Permission> all) =>
        all.FirstOrDefault(p => GlobalScopePermission.IsGlobalScope(p.Key));

    /// <summary>Whether a stored grant holds it: what the check box shows when a user or role is loaded.</summary>
    public static bool IsGranted(IEnumerable<string?>? keys) => keys?.Any(GlobalScopePermission.IsGlobalScope) ?? false;

    /// <summary>A user save: the list's choice — never <c>global_scope</c> by way of it — plus it when its box is ticked.</summary>
    public static List<Permission?> Compose(IEnumerable<Permission?> selected, Permission? globalScope, bool granted)
    {
        var result = selected.Where(p => p is not null && !GlobalScopePermission.IsGlobalScope(p.Key)).ToList();
        if (granted && globalScope is not null) result.Add(globalScope);
        return result;
    }

    /// <summary>The permission keys a role save sends, by the same rule.</summary>
    public static List<string> Compose(IEnumerable<string> selectedKeys, Permission? globalScope, bool granted)
    {
        var result = selectedKeys.Where(key => !GlobalScopePermission.IsGlobalScope(key)).ToList();
        if (granted && globalScope is not null) result.Add(globalScope.Key);
        return result;
    }
}
