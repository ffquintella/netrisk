namespace Model.Entities;

/// <summary>
/// The permission of the exceptional regime of the first risk-index profile (T463, S40 §11.4.1). It counts only as a
/// grant made directly to the user, read from the database (<c>RiskIndexExplicitPermission.HeldDirectlyAsync</c>). It
/// lives here, like <see cref="GlobalScopePermission"/>, so the user editors and the console can keep it out of bulk grants.
/// </summary>
public static class ExceptionalPublishPermission
{
    /// <summary>The permission key <c>Data/122.sql</c> seeds, granted to nobody.</summary>
    public const string PermissionKey = "risk_index_exceptional_publish";

    /// <summary>Whether a bulk grant ("every permission", "select all", a range) may include <paramref name="key"/>.</summary>
    public static bool IsBulkGrantable(string? key) => !IsExceptionalPublish(key);

    /// <summary>Whether <paramref name="key"/> is <see cref="PermissionKey"/>. Ordinal: keys are case-sensitive.</summary>
    public static bool IsExceptionalPublish(string? key) => string.Equals(key, PermissionKey, StringComparison.Ordinal);
}
