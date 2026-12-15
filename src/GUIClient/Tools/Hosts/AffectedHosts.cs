using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Findings;

namespace GUIClient.Tools.Hosts;

/// <summary>
/// What the affected-servers dialog (M82, T530, S70) opens on: the selected finding's plugin, title, source and CVEs.
/// <see cref="Kind"/> is the key proposed first — the plugin when the finding has one, else its exact title, else a CVE.
/// </summary>
public sealed record AffectedHostsSeed(string Kind, string? RuleId, string? Title, string? Source, IReadOnlyList<string> Cves)
{
    /// <summary>No finding selected: a CVE typed by hand, any scanner.</summary>
    public static AffectedHostsSeed None { get; } = new(AffectedHostsRules.Cve, null, null, null, []);

    public static AffectedHostsSeed FromFinding(string? ruleId, string? title, string? source, string? cves)
    {
        var rule = string.IsNullOrWhiteSpace(ruleId) ? null : ruleId.Trim();
        var name = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        var kind = rule is not null ? AffectedHostsRules.Plugin
            : name is not null ? AffectedHostsRules.Title
            : AffectedHostsRules.Cve;
        return new AffectedHostsSeed(kind, rule, name, string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
            AffectedHostsRules.ParseCves(cves));
    }

    /// <summary>The value this finding gives <paramref name="kind"/>: its rule id, its title or its first CVE; empty when none.</summary>
    public string ValueFor(string kind) => kind switch
    {
        AffectedHostsRules.Plugin => RuleId ?? string.Empty,
        AffectedHostsRules.Title => Title ?? string.Empty,
        _ => Cves.Count > 0 ? Cves[0] : string.Empty
    };

    /// <summary>
    /// The scanner proposed with <paramref name="kind"/>: the finding's own for a plugin or a title, whose ids and wording are
    /// only one tool's; none for a CVE, which is the key that crosses scanners.
    /// </summary>
    public string? SourceFor(string kind) => kind == AffectedHostsRules.Cve ? null : Source;
}

/// <summary>A row of the affected-servers grid, as shown and as exported (every column is text but the host id).</summary>
public sealed class AffectedHostRow
{
    public int HostId { get; init; }
    public string HostName { get; init; } = string.Empty;
    public string Ip { get; init; } = string.Empty;
    public string Severity { get; init; } = string.Empty;
    public string Lifecycle { get; init; } = string.Empty;
    public string Findings { get; init; } = string.Empty;
    public string FirstDetection { get; init; } = string.Empty;
    public string LastDetection { get; init; } = string.Empty;
    public string AssignedTo { get; init; } = string.Empty;
}

/// <summary>The dialog's choices and labelling, Avalonia-free so that <c>GUIClient.Tests</c> covers them.</summary>
public static class AffectedHostsPresentation
{
    /// <summary>The kinds, in the order the dialog offers them, with their localization keys.</summary>
    public static IReadOnlyList<(string Kind, string Key)> Kinds { get; } =
    [
        (AffectedHostsRules.Plugin, "AffectedHostsKindPlugin"),
        (AffectedHostsRules.Cve, "AffectedHostsKindCve"),
        (AffectedHostsRules.Title, "AffectedHostsKindTitle")
    ];

    /// <summary>The sorts offered, the server's default first, with their localization keys.</summary>
    public static IReadOnlyList<(string Sort, string Key)> Sorts { get; } =
    [
        (AffectedHostsRules.DefaultSort, "AffectedHostsSortSeverity"),
        (AffectedHostsRules.SortHostName, "AffectedHostsSortHostName"),
        ("-" + AffectedHostsRules.SortFindings, "AffectedHostsSortFindings"),
        ("-" + AffectedHostsRules.SortLastDetection, "AffectedHostsSortLastDetection"),
        (AffectedHostsRules.SortFirstDetection, "AffectedHostsSortFirstDetection"),
        (AffectedHostsRules.SortLifecycle, "AffectedHostsSortLifecycle")
    ];

    /// <summary>The localization key of a severity on the 0–4 scale: the impact names, anything else as the lowest.</summary>
    public static string SeverityKey(string? severity) => SeverityScale.Rank(severity) switch
    {
        4 => "Critical",
        3 => "High",
        2 => "Medium",
        1 => "Low",
        _ => "Insignificant"
    };

    /// <summary>Why the search cannot be sent yet, as a localization key, or null when it can.</summary>
    public static string? ProblemKey(string? kind, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "AffectedHostsValueRequiredMSG";
        if (kind == AffectedHostsRules.Cve && !AffectedHostsRules.IsCve(value)) return "AffectedHostsInvalidCveMSG";
        return value.Length > AffectedHostsRules.MaxValueLength ? "AffectedHostsValueTooLongMSG" : null;
    }

    public static int PageCount(int total, int pageSize) =>
        total <= 0 || pageSize <= 0 ? 1 : (total + pageSize - 1) / pageSize;

    public static AffectedHostRow Present(AffectedHostDto host, Func<string, string> localize, Func<DateTime, string> formatTime) =>
        new()
        {
            HostId = host.HostId,
            HostName = host.HostName ?? string.Empty,
            Ip = host.Ip ?? string.Empty,
            Severity = localize(SeverityKey(host.Severity)),
            Lifecycle = host.Lifecycle.ToString(),
            Findings = string.Create(CultureInfo.InvariantCulture, $"{host.OpenFindings}/{host.Findings}"),
            FirstDetection = formatTime(host.FirstDetection),
            LastDetection = formatTime(host.LastDetection),
            AssignedTo = string.Join(", ", host.Assignees.Where(a => !string.IsNullOrWhiteSpace(a)))
        };
}
