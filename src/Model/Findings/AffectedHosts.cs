using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DAL.Enums;

namespace Model.Findings;

/// <summary>
/// What <c>GET /Vulnerabilities/AffectedHosts</c> is asked (M82, T530, S70): one vulnerability, named by a
/// <see cref="Kind"/> and a <see cref="Value"/>, optionally narrowed to one scanner, and the page of hosts wanted.
/// </summary>
public class AffectedHostsQuery
{
    /// <summary>One of <see cref="AffectedHostsRules.Kinds"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>The plugin or rule id, the CVE id or the exact title.</summary>
    public string? Value { get; set; }

    /// <summary>The scanner (<c>ImportSource</c>) the findings must come from; null or blank for any.</summary>
    public string? Source { get; set; }

    /// <summary>False (the default) counts open findings only (<c>Active</c>, <c>Verified</c>).</summary>
    public bool IncludeClosed { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = AffectedHostsRules.DefaultPageSize;

    /// <summary>One of <see cref="AffectedHostsRules.SortFields"/>, <c>-</c> first for descending; null for the default.</summary>
    public string? Sort { get; set; }
}

/// <summary>One host showing the vulnerability, aggregated over its matching findings.</summary>
public class AffectedHostDto
{
    public int HostId { get; set; }

    public string? HostName { get; set; }

    public string? Ip { get; set; }

    /// <summary>The matching findings on this host.</summary>
    public int Findings { get; set; }

    /// <summary>How many of them are open (<c>Active</c> or <c>Verified</c>).</summary>
    public int OpenFindings { get; set; }

    /// <summary>The highest severity among them on the 0–4 scale, written as stored ("4" is Critical).</summary>
    public string Severity { get; set; } = "0";

    /// <summary>The most open lifecycle status among them (the lowest <see cref="FindingStatus"/>).</summary>
    public FindingStatus Lifecycle { get; set; } = FindingStatus.Active;

    public DateTime FirstDetection { get; set; }

    public DateTime LastDetection { get; set; }

    /// <summary>The distinct names of the analysts assigned to them, ordered.</summary>
    public List<string> Assignees { get; set; } = [];
}

/// <summary>A page of the hosts showing one vulnerability, with the totals over every page.</summary>
public class AffectedHostsPage
{
    public string Kind { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public string? Source { get; set; }

    public bool IncludeClosed { get; set; }

    /// <summary>Hosts the caller can see that show the vulnerability.</summary>
    public int TotalHosts { get; set; }

    /// <summary>The matching findings on those hosts.</summary>
    public int TotalFindings { get; set; }

    public int Page { get; set; }

    public int PageSize { get; set; }

    /// <summary>The sort applied, normalized (<c>-severity</c> when none was asked).</summary>
    public string Sort { get; set; } = AffectedHostsRules.DefaultSort;

    public List<AffectedHostDto> Items { get; set; } = [];
}

/// <summary>
/// The rules of the affected-hosts query, shared by the server (which enforces them) and the desktop (which says why a
/// search cannot be sent before sending it).
/// </summary>
public static partial class AffectedHostsRules
{
    public const string Plugin = "plugin";
    public const string Cve = "cve";
    public const string Title = "title";

    public static readonly IReadOnlyList<string> Kinds = [Plugin, Cve, Title];

    public const string SortHostName = "hostname";
    public const string SortSeverity = "severity";
    public const string SortFindings = "findings";
    public const string SortLifecycle = "lifecycle";
    public const string SortFirstDetection = "firstDetection";
    public const string SortLastDetection = "lastDetection";

    public static readonly IReadOnlyList<string> SortFields =
        [SortHostName, SortSeverity, SortFindings, SortLifecycle, SortFirstDetection, SortLastDetection];

    public const string DefaultSort = "-" + SortSeverity;

    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    /// <summary>The longest value accepted: a title, a rule id (stored up to 255) or a CVE id.</summary>
    public const int MaxValueLength = 500;

    /// <summary>The longest scanner name accepted (<c>ImportSource</c> is 255).</summary>
    public const int MaxSourceLength = 255;

    /// <summary>The kind in its canonical spelling, or null when it is not one of <see cref="Kinds"/>.</summary>
    public static string? CanonicalKind(string? kind) =>
        Kinds.FirstOrDefault(k => string.Equals(k, kind?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="value"/> is a CVE id (<c>CVE-YYYY-NNNN</c>, four to seven digits), any case.</summary>
    public static bool IsCve(string? value) => value is not null && CvePattern().IsMatch(value.Trim());

    /// <summary>
    /// The CVE ids of a finding's comma-separated <c>Cves</c> (the legacy importer leaves a trailing comma), upper-cased,
    /// once each, in order; anything that is not a CVE id is dropped.
    /// </summary>
    public static List<string> ParseCves(string? cves) =>
        string.IsNullOrWhiteSpace(cves)
            ? []
            : cves.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(IsCve)
                .Select(c => c.ToUpperInvariant())
                .Distinct()
                .ToList();

    /// <summary>
    /// Why the search cannot be sent — the parameter at fault and the server's reason — or null when it can. The reason
    /// never repeats the caller's value.
    /// </summary>
    public static (string Parameter, string Reason)? Problem(string? kind, string? value, string? source)
    {
        var canonical = CanonicalKind(kind);
        if (canonical is null) return ("kind", $"The kind must be one of {string.Join(", ", Kinds)}.");
        if (string.IsNullOrWhiteSpace(value)) return ("value", "Name the vulnerability to look for.");
        if (value.Length > MaxValueLength) return ("value", $"The value is longer than {MaxValueLength} characters.");
        if (canonical == Cve && !IsCve(value)) return ("value", "The value is not a CVE id (CVE-YYYY-NNNN).");
        if (source is { Length: > MaxSourceLength })
            return ("source", $"The source is longer than {MaxSourceLength} characters.");
        return null;
    }

    [GeneratedRegex(@"^CVE-\d{4}-\d{4,7}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CvePattern();
}
