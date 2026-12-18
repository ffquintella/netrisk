namespace ServerServices.Plugins;

/// <summary>
/// Orders two plugin version strings.
///
/// Needed because a plugin's version is whatever string its <c>PluginVersion</c> property returns,
/// and the administration list has to choose which of two installations of the same plugin to show.
/// Semantic ordering matters for exactly the case this was written for: "1.2.10" is newer than
/// "1.2.9", which an ordinal comparison gets backwards.
/// </summary>
public static class PluginVersionOrder
{
    /// <summary>
    /// Negative when <paramref name="left"/> is the older version, positive when it is the newer,
    /// zero when they order equally.
    /// </summary>
    /// <remarks>
    /// A version that is not dotted numerics ("2026.1-rc1", "") cannot be ordered numerically, so it
    /// falls back to a case-insensitive ordinal comparison rather than being treated as zero -- the
    /// point is a total, stable order, not a correct reading of every versioning scheme anyone might
    /// use.
    /// </remarks>
    public static int Compare(string? left, string? right)
    {
        var l = (left ?? string.Empty).Trim();
        var r = (right ?? string.Empty).Trim();

        if (Version.TryParse(l, out var lv) && Version.TryParse(r, out var rv))
            return lv.CompareTo(rv);

        return string.Compare(l, r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Orders two versions only when both are dotted numbers; false when they cannot be ordered.</summary>
    /// <remarks>
    /// The approval rules use this, never <see cref="Compare"/>: an ordinal fallback ranks
    /// "1.10.0-hotfix" above "1.9.0", which would carry grants over to what is really a downgrade.
    /// </remarks>
    public static bool TryCompare(string? left, string? right, out int order)
    {
        order = 0;
        if (!Version.TryParse((left ?? string.Empty).Trim(), out var lv)) return false;
        if (!Version.TryParse((right ?? string.Empty).Trim(), out var rv)) return false;
        order = lv.CompareTo(rv);
        return true;
    }
}
