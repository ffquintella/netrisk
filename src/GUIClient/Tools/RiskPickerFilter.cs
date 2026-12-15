using System;

namespace GUIClient.Tools;

/// <summary>
/// The rules behind the risk picker of the vulnerability editor: what a list entry reads as and
/// which risks a typed filter keeps. Pure, so it can be tested without Avalonia.
/// </summary>
public static class RiskPickerFilter
{
    /// <summary>
    /// A risk matches when the filter is part of its subject or of its id (a leading "#" is
    /// ignored, so "#123" and "123" both find risk 123). Case-insensitive; an empty filter keeps all.
    /// </summary>
    public static bool Matches(int id, string? subject, string? filter)
    {
        var text = filter?.Trim();
        if (string.IsNullOrEmpty(text)) return true;

        var idText = text.TrimStart('#');
        if (idText.Length == 0) return true; // a lone "#" is a filter still being typed

        return (subject ?? string.Empty).Contains(text, StringComparison.OrdinalIgnoreCase)
               || id.ToString().Contains(idText, StringComparison.Ordinal);
    }

    /// <summary>The list entry text: the id first, so look-alike titles can be told apart.</summary>
    public static string Label(int id, string? subject) => $"#{id} · {subject}";
}
