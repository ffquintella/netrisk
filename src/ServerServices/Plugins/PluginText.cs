using System.Globalization;
using System.Text;

namespace ServerServices.Plugins;

/// <summary>
/// The one sanitiser for text a plugin supplies — manifest labels and explanations, ADR 0001's field specs, and (M94)
/// query results (S79 D1.6). Removes control characters and Unicode <em>format</em> characters (bidirectional overrides
/// and isolates, zero-width joiners), collapses every run of whitespace, newlines included, into one space, and cuts at
/// a cap with an ellipsis. <c>PluginTextSanitizerTest</c> pins each rule.
/// </summary>
public static class PluginText
{
    public const string Ellipsis = "…";

    /// <summary>The cleaned text, or null when nothing printable is left.</summary>
    public static string? Sanitize(string? value, int maxLength) => Clean(value, maxLength, collapseWhitespace: true);

    /// <summary>
    /// ADR 0001's mode for declared vault fields: a control character, a line break included, is removed rather than
    /// turned into a space. Unlike ADR 0001's original rule, format characters go too and a cut drops the space before
    /// its ellipsis (<c>PluginFieldSpecProjectionTest.StripsFormatCharactersAndTheSpaceBeforeACut</c>).
    /// </summary>
    public static string? SanitizeRemovingControls(string? value, int maxLength) =>
        Clean(value, maxLength, collapseWhitespace: false);

    private static string? Clean(string? value, int maxLength, bool collapseWhitespace)
    {
        if (string.IsNullOrEmpty(value) || maxLength < 1) return null;

        var builder = new StringBuilder(Math.Min(value.Length, maxLength + 8));
        var pendingSpace = false;

        foreach (var c in value)
        {
            if (collapseWhitespace && IsWhiteSpaceLike(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format) continue;

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        var cleaned = collapseWhitespace ? builder.ToString() : builder.ToString().Trim();
        if (cleaned.Length == 0) return null;
        if (cleaned.Length <= maxLength) return cleaned;

        var cut = maxLength - 1;
        if (cut > 0 && char.IsHighSurrogate(cleaned[cut - 1])) cut--;

        return cleaned[..cut].TrimEnd() + Ellipsis;
    }

    /// <summary>Whitespace, line and paragraph separators, and the control characters that break a line or a column.</summary>
    private static bool IsWhiteSpaceLike(char c) =>
        char.IsWhiteSpace(c) ||
        char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
