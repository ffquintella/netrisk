using System;
using System.Linq;

namespace Model.Agents;

/// <summary>
/// The agent-context header the desktop client sends on the API calls an agent tool makes (T358, S55):
/// <c>X-NetRisk-Agent: &lt;registration id&gt;</c>. Informational: the API records it next to the authenticated user, so a
/// forged value can never change who the caller is or what they may do (<c>API.Tests/Security/AgentContextHeaderTest</c>).
/// Its one other reader only takes away: a request carrying it is refused a governance override (T496). Shared by the client that sends it and the server that records it.
/// </summary>
public static class AgentContextHeader
{
    public const string Name = "X-NetRisk-Agent";

    /// <summary>
    /// A registration id is exactly what the desktop issues: <c>RandomGenerator.RandomToken(16)</c>, 16 random bytes as
    /// unpadded base64url — 22 characters. Any other length is not an id and is ignored.
    /// </summary>
    public const int Length = 22;

    /// <summary>The registration id in <paramref name="value"/>, or null. Anything else is ignored, never cleaned.</summary>
    public static string? Parse(string? value)
    {
        if (value is null || value.Length != Length) return null;
        return value.All(IsTokenChar) ? value : null;
    }

    public static bool IsValid(string? value) => Parse(value) is not null;

    private static bool IsTokenChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

    /// <summary>
    /// M72 D5: the optional name the agent's registration carries on the desktop. A label for the server's log line only,
    /// written there as declared: never an identity, never the audit actor, never read by authorization.
    /// </summary>
    public const string DeclaredNameHeader = "X-NetRisk-Agent-Name";

    public const int MaxDeclaredNameLength = 48;

    /// <summary>
    /// The declared name in a received header, or null. Validated whole and never cleaned or cut: 1 to 48 printable ASCII
    /// characters other than <c>&lt; &gt; " \ ` { }</c>, not blank. Anything else is dropped entire.
    /// </summary>
    public static string? ParseDeclaredName(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxDeclaredNameLength) return null;
        return value.All(IsDeclaredNameChar) && value.Trim().Length > 0 ? value : null;
    }

    private static bool IsDeclaredNameChar(char c) => c is >= ' ' and <= '~' and not ('<' or '>' or '"' or '\\' or '`' or '{' or '}');

    /// <summary>
    /// What the client sends for a registration's display name, or null: invisible and control characters dropped, each
    /// run of spaces or line breaks one space, accents removed, any other character '?', at most 48 characters. The result
    /// always passes <see cref="ParseDeclaredName"/>.
    /// </summary>
    public static string? DeclaredName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return null;
        var text = new System.Text.StringBuilder();
        var space = false;
        foreach (var rune in displayName.Normalize(System.Text.NormalizationForm.FormD).EnumerateRunes())
        {
            if (System.Text.Rune.IsWhiteSpace(rune))
            {
                space = text.Length > 0;
                continue;
            }
            if (System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate
                or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned
                or System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark)
                continue;
            if (text.Length + (space ? 2 : 1) > MaxDeclaredNameLength) break;
            if (space) text.Append(' ');
            space = false;
            text.Append(rune.Value < 0x80 && IsDeclaredNameChar((char)rune.Value) ? (char)rune.Value : '?');
        }
        return ParseDeclaredName(text.ToString().Trim());
    }

    /// <summary>
    /// The audit actor of a write made through an agent: <c>"&lt;login&gt; via agent &lt;id&gt;"</c>, at most
    /// <paramref name="maxLength"/> characters. The login is always kept whole (cut only if it alone exceeds the column);
    /// the agent annotation is what gets shortened. Without a valid agent id, the login.
    /// </summary>
    public static string Actor(string login, string? agentHeader, int maxLength = 64)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (login.Length >= maxLength) return login[..maxLength];
        var agent = Parse(agentHeader);
        if (agent is null) return login;

        var actor = login + " via agent " + agent;
        return actor.Length <= maxLength ? actor : actor[..maxLength];
    }
}
