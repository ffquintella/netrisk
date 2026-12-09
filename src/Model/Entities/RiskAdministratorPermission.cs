namespace Model.Entities;

/// <summary>
/// The permission that lets a user close a risk past the governance rules that would refuse it (T496, S66). It counts
/// only as a grant made directly to the user, read from the database at the close (<c>RisksService.HoldsRiskAdministratorAsync</c>):
/// a role's grant, the administrator flag and the token's claims do not. Holding it changes nothing on its own: the
/// close must also opt in with a written justification. Kept here, like <see cref="GlobalScopePermission"/>, so the user
/// editor and the console can keep it out of bulk grants. Design: docs/features/risk-administrator-permission.md.
/// </summary>
public static class RiskAdministratorPermission
{
    /// <summary>The permission key <c>Data/127.sql</c> seeds, granted to nobody.</summary>
    public const string PermissionKey = "risk_administrator";

    /// <summary>Shortest justification, trimmed: the convention of the other governance reasons (<c>AiGovernanceLimits</c>).</summary>
    public const int JustificationMinLength = 10;

    /// <summary>Longest justification, trimmed: the close reason's bound.</summary>
    public const int JustificationMaxLength = 1000;

    /// <summary>Whether a bulk grant ("every permission", "select all", a range) may include <paramref name="key"/>.</summary>
    public static bool IsBulkGrantable(string? key) => !IsRiskAdministrator(key);

    /// <summary>Whether <paramref name="key"/> is <see cref="PermissionKey"/>. Ordinal: keys are case-sensitive.</summary>
    public static bool IsRiskAdministrator(string? key) => string.Equals(key, PermissionKey, StringComparison.Ordinal);

    /// <summary>
    /// Why <paramref name="justification"/> cannot carry an override, or null when it can. Required, within the bounds
    /// once trimmed, and one line of visible text: a control (line breaks included) or format character (bidi marks,
    /// zero-width) would let a holder forge a line in the plain-text logs, the audit trail or the notification.
    /// </summary>
    public static string? JustificationRefusal(string? justification)
    {
        var text = justification?.Trim() ?? string.Empty;
        if (text.Length < JustificationMinLength)
            return $"A governance override needs a written justification of at least {JustificationMinLength} characters.";
        if (text.Length > JustificationMaxLength)
            return $"A governance override justification is at most {JustificationMaxLength} characters.";
        foreach (var rune in text.EnumerateRunes())
            if (System.Text.Rune.IsControl(rune) ||
                System.Text.Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format)
                return "A governance override justification is one line of text, with no control or invisible formatting characters.";
        return null;
    }
}
