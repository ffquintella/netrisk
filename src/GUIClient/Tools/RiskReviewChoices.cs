using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Risks;

namespace GUIClient.Tools;

/// <summary>One entry of the close dialog's "superseded by" picker; <see cref="RiskId"/> is null for "none".</summary>
public sealed record SupersedingRiskOption(int? RiskId, string Label);

/// <summary>
/// M72 D6 (T465/T467): what the risk screens offer for a risk review — the successor of a closed risk and the existing
/// plans to link — held to the server's rules so the screen never offers what <c>RisksController</c> refuses. Free of
/// Avalonia so <c>GUIClient.Tests</c> compiles it directly (<c>RiskReviewChoicesTest</c>).
/// </summary>
public static class RiskReviewChoices
{
    private const string SupersedingRulePrefix = "superseded_by_";

    /// <summary>
    /// "None" first, then every open risk of <paramref name="register"/> other than the one being closed, once each, by
    /// id. The register is the list the screen already shows, which the server filled within the caller's visibility.
    /// </summary>
    public static IReadOnlyList<SupersedingRiskOption> SupersedingOptions(IEnumerable<Risk>? register, int closingRiskId,
        string noneLabel)
    {
        var closed = RiskHelper.GetRiskStatusName(RiskStatus.Closed);

        var successors = (register ?? [])
            .Where(r => r.Id != closingRiskId && !string.Equals(r.Status, closed, StringComparison.Ordinal))
            .GroupBy(r => r.Id)
            .Select(g => g.First())
            .OrderBy(r => r.Id)
            .Select(r => new SupersedingRiskOption(r.Id, $"#{r.Id} {r.Subject}"));

        return [new SupersedingRiskOption(null, noneLabel), ..successors];
    }

    /// <summary>
    /// The closure the dialog posts. <c>UserId</c> and <c>ClosureDate</c> are sent as before but the server stamps both
    /// (M72 D5); the successor travels as its id only.
    /// </summary>
    public static Closure NewClosure(int riskId, int userId, int closeReason, string? notes,
        SupersedingRiskOption? supersededBy) => new()
    {
        RiskId = riskId,
        UserId = userId,
        ClosureDate = DateTime.Now,
        CloseReason = closeReason,
        Note = notes ?? "",
        SupersededByRiskId = supersededBy?.RiskId
    };

    /// <summary>Whether the server refused the closure because of its successor (<c>superseded_by_*</c>).</summary>
    public static bool IsSupersedingRefusal(string? ruleName) =>
        ruleName?.StartsWith(SupersedingRulePrefix, StringComparison.Ordinal) ?? false;

    /// <summary>The plans the user can read, once each, by name: the choices of "link an existing plan".</summary>
    public static IReadOnlyList<IncidentResponsePlan> LinkablePlans(IEnumerable<IncidentResponsePlan>? readable) =>
        (readable ?? [])
            .GroupBy(p => p.Id)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Id)
            .ToList();
}
