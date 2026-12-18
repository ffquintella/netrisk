using System;
using System.Collections.Generic;
using System.Linq;
using Model.RiskIndex;

namespace GUIClient.Tools.RiskIndex;

/// <summary>
/// The node-key facts a screen outside the module needs to store a node it picked (the main dashboard's <c>node</c>
/// setting, S61 §6.4): the organisation root, whether a text is a key the grammar accepts as written, and the tab terms
/// of the asset-class filter. Pure, over the shared <see cref="RiskIndexNodeKey"/>; it reads no index value.
/// </summary>
public static class NodeKeyRules
{
    /// <summary>The organisation root, <c>org</c>.</summary>
    public const string Organization = RiskIndexNodeKey.Organization;

    /// <summary>A key the grammar accepts, exactly as given: not blank, no padding, at most 128 characters.</summary>
    public static bool IsCanonicalText(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= RiskIndexNodeKey.MaxLength &&
        string.Equals(value, value.Trim(), StringComparison.Ordinal) && RiskIndexNodeKey.TryParse(value, out _);

    /// <summary>The class terms of the module's asset tabs (<c>devices</c>, <c>internetfacing</c>, …), in tab order.</summary>
    public static IReadOnlyList<string> TabTerms { get; } =
        RiskIndexNodeKey.TabTerms.OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList();
}
