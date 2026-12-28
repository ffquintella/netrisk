using System;
using System.Collections.Generic;
using System.Linq;
using Tools.Security;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// Whether a plugin window's link may be drawn and opened (S79 D4.2, T618): <c>https</c> on its own port, with no user name
/// in it, to exactly one of the hosts the administrator granted. The server checked the same before sending it; the desktop
/// asks again when it draws the link and when it is clicked. Proven by <c>PluginLinkPolicyTest</c>.
/// </summary>
public static class PluginLinkPolicy
{
    /// <summary>The address to open, or null when the link may not be.</summary>
    public static string? Admit(string? url, IReadOnlyCollection<string> grantedHosts) =>
        ExternalUrlPolicy.TryParseOpenable(url, out var uri) &&
        uri!.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        grantedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase)
            ? uri.AbsoluteUri
            : null;
}
