using System;
using System.Collections.Generic;
using System.Linq;
using Model.Governance;

namespace GUIClient.Tools.Severity;

/// <summary>
/// Reads a risk's severity from the score lookup the register already loads, and counts the ones at or above a level.
/// A risk whose score has not loaded (or never existed) is <c>s0</c>, so it falls out of a filter rather than hiding
/// behind one: the register screen tells the user how many are shown of the total.
/// </summary>
public static class RiskRegisterSeverity
{
    public static int Of(int riskId, IReadOnlyDictionary<int, RiskScorePair>? scores) =>
        scores is not null && scores.TryGetValue(riskId, out var pair)
            ? SeverityScale.FromRiskScorePair(pair)
            : SeverityScale.Min;

    public static int CountAtLeast(IEnumerable<int> riskIds, IReadOnlyDictionary<int, RiskScorePair>? scores, int minimum)
    {
        ArgumentNullException.ThrowIfNull(riskIds);
        return riskIds.Count(id => Of(id, scores) >= minimum);
    }
}
