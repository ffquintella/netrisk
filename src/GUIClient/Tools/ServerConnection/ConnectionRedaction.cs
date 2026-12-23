using System;
using System.Text.RegularExpressions;

namespace GUIClient.Tools.ServerConnection;

/// <summary>
/// What may leave the diagnostics window: the report is meant to be pasted into a ticket. An address keeps its scheme,
/// host, port and path; a user name, password, query or fragment is dropped wherever an address appears.
/// </summary>
public static partial class ConnectionRedaction
{
    /// <summary>The address without user name, password, query or fragment.</summary>
    public static string Url(string? url)
    {
        var text = url?.Trim() ?? string.Empty;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/')
            // Not an address: nothing says where a password ends, so only what follows the last '@' is kept.
            : text[(text.LastIndexOf('@') + 1)..].Split('?', '#')[0];
    }

    /// <summary>A message with every address in it reduced the same way.</summary>
    public static string Text(string text) => Query().Replace(UserInfo().Replace(text, "//"), string.Empty);

    // Greedy up to the last '@' before the path, so an unescaped '@' in a password does not leave its tail behind.
    [GeneratedRegex(@"//[^/\s?#]*@")]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?<=//[^\s?#]*)[?#][^\s'"")]*")]
    private static partial Regex Query();
}
