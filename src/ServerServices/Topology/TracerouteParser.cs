using System.Net;
using System.Text.RegularExpressions;

namespace ServerServices.Topology;

/// <summary>
/// Reads the hop addresses out of a scanner's traceroute output (S83, M112, T716). Pure and forgiving: a line is a hop only
/// when it is, after trimming, a bare IP address or "N  ip" / "N. ip" with an optional trailing note. Anything else (the
/// banner, "Hop Count: 3", blank lines, unreadable text) is ignored, and output with no readable hop gives an empty list, which
/// the caller logs and skips. Consecutive repeats are collapsed and the hop count is capped so hostile output cannot flood the table.
/// </summary>
public static class TracerouteParser
{
    public const int MaxHops = 64;

    private static readonly Regex HopLine = new(@"^(?:\d{1,3}[.):]?\s+)?(?<ip>[0-9A-Fa-f:.]+)(?:\s.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The scanner plugins whose output is a traceroute: Nessus 10287 and anything titled "Traceroute".</summary>
    public static bool IsTracerouteFinding(string? ruleId, string? title) =>
        ruleId == "10287" || string.Equals(title?.Trim(), "Traceroute", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Parse(string? output)
    {
        var hops = new List<string>();
        if (string.IsNullOrWhiteSpace(output)) return hops;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.Length > 200) continue;

            var m = HopLine.Match(line);
            if (!m.Success) continue;

            var text = m.Groups["ip"].Value;
            // "1" alone parses as an address; a hop must look like one.
            if (!text.Contains('.') && !text.Contains(':')) continue;
            if (!IPAddress.TryParse(text, out var ip)) continue;

            var canonical = ip.ToString();
            if (hops.Count > 0 && hops[^1] == canonical) continue;

            hops.Add(canonical);
            if (hops.Count >= MaxHops) break;
        }

        return hops;
    }
}
