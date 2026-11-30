namespace Model.Entities;

/// <summary>
/// The permission that gives a user global entity scope without making them an administrator (T410, S58,
/// docs/features/global-scope-permission.md). Its holder is issued <c>scope=global</c> as an administrator is, never
/// the <c>Admin</c> role claim. <c>EntityScopeClaims.GrantsGlobalScope</c> is the one rule.
/// </summary>
public static class GlobalScopePermission
{
    /// <summary>The permission key <c>Data/119.sql</c> seeds, granted to nobody.</summary>
    public const string PermissionKey = "global_scope";

    /// <summary>
    /// Whether a bulk grant ("every permission", "select all", a range or a multi-item move) may include
    /// <paramref name="key"/>: every permission but this one, which is granted on purpose through its own check box.
    /// </summary>
    public static bool IsBulkGrantable(string? key) => !IsGlobalScope(key);

    /// <summary>Whether <paramref name="key"/> is <see cref="PermissionKey"/>. Ordinal: keys are case-sensitive.</summary>
    public static bool IsGlobalScope(string? key) => string.Equals(key, PermissionKey, StringComparison.Ordinal);
}
