using System.Collections.Generic;
using Model.Entities;

namespace Model.RiskIndex;

/// <summary>The permissions of the Consolidated Risk Index (S40 §11.1), seeded with the index tables (T243).</summary>
public static class RiskIndexPermissions
{
    /// <summary>The dashboard and read API; reading profiles and, with unrestricted scope, previews, bridges and history.</summary>
    public const string View = "risk_index_view";

    /// <summary>Draft, validation, preview, submission, annotations and source editing.</summary>
    public const string Configure = "risk_index_configure";

    /// <summary>
    /// Approve, reject, attach evidence, suspend and publish — and see the index during the shadow pilot. Approval needs
    /// it explicitly, through an approver role: the administrator flag does not approve weights (S40 §11.4).
    /// </summary>
    public const string Approve = "risk_index_approve";

    /// <summary>
    /// The exceptional regime of the first profile (S40 §11.4.1; T463): approve the first profile without the committee's
    /// rite, and publish it. It counts only as a grant made directly to the user (<c>permission_to_user</c>), read from the
    /// database — never through a role, the administrator flag or a token claim (<see cref="ExceptionalPublishPermission"/>,
    /// which also keeps it out of every bulk grant).
    /// </summary>
    public const string ExceptionalPublish = ExceptionalPublishPermission.PermissionKey;
}

/// <summary>
/// The rules of the exceptional regime of the first profile (S40 §11.4.1; T463) that the server and the module share: the
/// mark a profile approved under it carries in <c>approval_grant_source</c> and the justification's bound. The permission
/// key is <see cref="RiskIndexPermissions.ExceptionalPublish"/>.
/// </summary>
public static class RiskIndexExceptionalRegime
{
    /// <summary>The <c>approval_grant_source</c> of a profile approved without the rite (the normal path writes <c>role:{id}</c>).</summary>
    public const string GrantSource = "exception";

    /// <summary>The justification the approver writes, trimmed: 1 to this many characters.</summary>
    public const int MaxJustificationLength = 2000;

    /// <summary>Whether a profile's <c>approval_grant_source</c> marks it as approved without the rite.</summary>
    public static bool IsExceptionGrantSource(string? grantSource) =>
        string.Equals(grantSource, GrantSource, StringComparison.Ordinal);

    /// <summary>
    /// Whether a trimmed justification may enter the audit text: one line of well-formed text with a letter or a digit, and no
    /// control, format or line-separator character (newlines, zero-width marks, bidi overrides), any of which could forge
    /// or hide part of the entry. The server refuses the rest with <c>justification_invalid</c>; the client asks the same.
    /// </summary>
    public static bool IsAcceptableJustification(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var meaningful = false;
        for (var i = 0; i < text.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var used) != System.Buffers.OperationStatus.Done)
                return false;
            if (IsUnsafeInAuditText(rune)) return false;
            meaningful |= System.Text.Rune.IsLetterOrDigit(rune);
            i += used;
        }

        return meaningful;
    }

    /// <summary>The characters no audit text carries verbatim: Cc, Cf, Zl and Zp.</summary>
    public static bool IsUnsafeInAuditText(System.Text.Rune rune) => System.Text.Rune.GetUnicodeCategory(rune) is
        System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or
        System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator;
}

/// <summary>
/// The roles T293 seeds when absent (product-owner decision 2026-10-05): the Risk Manager and the Risk Administrator act
/// for the IT Risk Committee when approving profiles. Neither is an administrator role.
/// </summary>
public static class RiskIndexRoles
{
    /// <summary>Gerente de Riscos.</summary>
    public const string RiskManager = "RiskManager";

    /// <summary>Administrador de Riscos.</summary>
    public const string RiskAdministrator = "RiskAdministrator";

    /// <summary>The second-line author role seeded with the base schema (<c>Data/1.sql</c>).</summary>
    public const string RiskAnalyst = "RiskAnalyst";

    /// <summary>The seeded system administrator role, which this seed never grants an index permission.</summary>
    public const string Administrator = "Administrator";

    /// <summary>The default of <c>risk_index_approver_roles</c>: the two approver roles, comma-separated.</summary>
    public const string DefaultApproverRoles = RiskManager + "," + RiskAdministrator;

    /// <summary>What each seeded role receives (S40 §11.1). Administrator receives nothing: approval is never admin-implied.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> SeededGrants =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [RiskManager] = [RiskIndexPermissions.View, RiskIndexPermissions.Configure, RiskIndexPermissions.Approve,
                EntityPermissions.RiskContext],
            [RiskAdministrator] = [RiskIndexPermissions.View, RiskIndexPermissions.Configure, RiskIndexPermissions.Approve,
                EntityPermissions.RiskContext],
            [RiskAnalyst] = [RiskIndexPermissions.View, RiskIndexPermissions.Configure]
        };
}
