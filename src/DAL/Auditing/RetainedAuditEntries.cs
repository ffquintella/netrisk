using DAL.Entities;

namespace DAL.Auditing;

/// <summary>
/// The <c>audit_logs</c> rows the retention never purges (T463, S40 §11.4.1): the explicit entries that say a risk-index
/// profile was approved, or published, without the approval rite. Each names the approver and the justification, and the
/// spec requires a record of that act that the retention does not erase; these rows are that record, kept in the trail the
/// product already shows. Literal names, so the retention code never names an index type (S40 §11.5).
/// </summary>
public static class RetainedAuditEntries
{
    /// <summary>The <see cref="AuditLog.EntityType"/> of both entries: the profile's CLR name.</summary>
    public const string ProfileEntityType = "RiskIndexProfile";

    /// <summary>The <see cref="AuditLog.Field"/> of the exceptional approval's entry.</summary>
    public const string ExceptionalApprovalField = "ExceptionalApproval";

    /// <summary>The <see cref="AuditLog.Field"/> of the entry of the publication of a profile approved by exception.</summary>
    public const string ExceptionalPublicationField = "ExceptionalPublication";

    /// <summary>Whether the row is one the retention keeps. The same rule as <see cref="Purgeable"/>, for one row.</summary>
    public static bool IsRetained(AuditLog row) =>
        row.EntityType == ProfileEntityType &&
        (row.Field == ExceptionalApprovalField || row.Field == ExceptionalPublicationField);

    /// <summary>The rows the retention may delete: every one but the retained entries. Translatable to SQL.</summary>
    public static IQueryable<AuditLog> Purgeable(IQueryable<AuditLog> rows) =>
        rows.Where(a => a.EntityType != ProfileEntityType ||
                        (a.Field != ExceptionalApprovalField && a.Field != ExceptionalPublicationField));
}
