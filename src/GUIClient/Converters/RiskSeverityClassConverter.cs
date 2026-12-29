using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;
using GUIClient.Tools.Severity;
using Model.Governance;

namespace GUIClient.Converters;

/// <summary>
/// The style class (<c>s0</c>..<c>s4</c>) of one row of the risk register, for the severity edge (S83). A multi-value
/// converter for the same reason as <see cref="RiskScoreSummaryConverter"/>: the list is bound to the DAL entity and the
/// score lives in the view-model's lookup. Inputs: the risk id, then the score lookup.
/// </summary>
public class RiskSeverityClassConverter : IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 2 || values[0] is not int riskId) return SeverityScale.SeverityClass(0);

        // An unresolved lookup is "not loaded yet" while the list virtualises, never an error.
        var scores = values[1] as IReadOnlyDictionary<int, RiskScorePair>;
        return SeverityScale.SeverityClass(RiskRegisterSeverity.Of(riskId, scores));
    }
}
