using Microsoft.EntityFrameworkCore;
using Model.RiskIndex;
using ServerServices.RiskIndex.Read;

namespace ServerServices.RiskIndex.Profiles;

/// <summary>
/// The shadow pilot's rules outside the dashboard's own check (S39 §13.3; S40 §8.4, §11.3; S61 §5.1): who reads what a
/// profile produced (<see cref="RefusalAsync"/>), and the closed list of dashboard reads exempt from the pilot
/// (<see cref="ExemptReads"/>, product-owner decision P-1). <c>RiskIndexShadowRuleTest</c> pins both halves.
/// </summary>
public static class RiskIndexShadowRule
{
    /// <summary>
    /// The read-service methods a <c>risk_index_view</c> holder calls while the index is in <c>shadow</c>: vendor readings,
    /// never an ICR value, whose responses carry the publication state. Read by <c>EnsureNotInShadowAsync</c>, never by a
    /// route; a new entry needs a product-owner decision recorded in S61 §12.
    /// </summary>
    public static IReadOnlyList<string> ExemptReads { get; } =
    [
        nameof(IRiskIndexReadService.GetIndicatorsAsync),
        nameof(IRiskIndexReadService.GetIndicatorHistoryAsync)
    ];

    /// <summary>Whether <paramref name="read"/> (a method name of <see cref="IRiskIndexReadService"/>) is on the closed list.</summary>
    public static bool IsExempt(string? read) =>
        read is not null && ExemptReads.Contains(read, StringComparer.Ordinal);

    /// <summary>
    /// During the shadow pilot: administrators, the committee (explicit <c>risk_index_approve</c>), the third line (explicit
    /// <c>third_line_assurance</c>; M59, T288) and, with <c>risk_index_configure</c>, the profile's own authors, editors and
    /// submitter. Shared by the preview, bridge and history reads and by the committee's minutes.
    /// </summary>
    internal static async Task<RiskIndexException?> RefusalAsync(DAL.Context.NRDbContext db, DAL.Entities.RiskIndexProfile profile,
        int userId, bool isAdmin, Func<string, bool> holds, CancellationToken ct)
    {
        if (isAdmin || holds(RiskIndexPermissions.Approve)) return null;

        // The third line's assurance reads the profiles, previews, bridges and their audit trail (S39 §10.4) — the endpoint
        // still needs risk_index_view and the values global scope, and every write refuses it (T198).
        if (holds(Model.DecisionCycle.ThirdLineAssurance.PermissionKey)) return null;

        var published = string.Equals((await db.Settings.AsNoTracking()
                .Where(s => s.Name == DAL.Enums.RiskIndexSettingKeys.Publication).Select(s => s.Value).FirstOrDefaultAsync(ct))?.Trim(),
            DAL.Enums.RiskIndexSettingKeys.PublicationPublished, StringComparison.OrdinalIgnoreCase);
        if (published) return null;

        if (holds(RiskIndexPermissions.Configure) && (await RiskIndexProfileAuthors.ReadAsync(db, profile, ct)).Contains(userId))
            return null;

        return RiskIndexException.Forbidden(RiskIndexErrors.InShadow,
            "The index is in its shadow pilot: the committee, administrators and this draft's authors read its values.");
    }
}
