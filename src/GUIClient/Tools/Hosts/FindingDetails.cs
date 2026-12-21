// Explicit usings: GUIClient.Tests compiles this file (Tools/Hosts/*.cs) and has no implicit usings.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.ExploitationSignals;
using Tools.ExploitationSignals;

namespace GUIClient.Tools.Hosts;

/// <summary>
/// The CVEs a finding is about (T669): those its title names (a scanner that reports one CVE per finding titles it
/// <c>CVE-2099-0001</c>, in any case) and those its <c>cves</c> field lists. Canonical upper case, no duplicates,
/// title first. An empty list means the finding is not a CVE and the details dialog shows no CVE section.
/// </summary>
public static partial class FindingCveIds
{
    // Not anchored: a title such as "CVE-2099-0001: a component" names the CVE too. The look-arounds keep it from
    // matching inside a longer token ("XCVE-…", "CVE-2099-00011" read as CVE-2099-0001).
    [GeneratedRegex(@"(?<![A-Za-z0-9])CVE-[0-9]{4}-[0-9]{4,}(?![0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InText();

    public static IReadOnlyList<string> Extract(string? title, string? cves)
    {
        var ids = new List<string>();

        if (!string.IsNullOrWhiteSpace(title))
            foreach (Match match in InText().Matches(title))
                Add(ids, CveIds.Normalize(match.Value));

        foreach (var id in CveIds.Parse(cves)) Add(ids, id);

        return ids;
    }

    private static void Add(List<string> ids, string? id)
    {
        if (id != null && !ids.Contains(id, StringComparer.Ordinal)) ids.Add(id);
    }
}

/// <summary>One label/value line of the finding details dialog.</summary>
public sealed record FindingDetailField(string Label, string Value);

/// <summary>One free-text block of the finding details dialog (description, solution, details).</summary>
public sealed record FindingDetailSection(string Title, string Text);

/// <summary>
/// What the Hosts view's finding details dialog shows (T669, S38), Avalonia-free so <c>GUIClient.Tests</c> covers it.
/// A field with nothing in it is left out rather than shown blank: a null score, a never-set date, an empty vector.
/// </summary>
public static class FindingDetailsPresentation
{
    /// <summary>Every resource key this class and <see cref="CveExplanations"/> compute — held against the three
    /// resource files by a test, because <c>LocalizationCoverageTest</c> only sees literal keys.</summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        "Host", "Score", "CVSS3", "FindingDetailsCvss3Vector", "Cvss", "FindingDetailsCvssVector", "FindingDetailsVpr",
        "ExploitAvailable", "FindingDetailsExploitCodeMaturity", "FindingDetailsExploitedByScanner", "FirstDetection",
        "LastDetection", "DetectionCount", "FixTeam", "Analyst", "Technology", "CVEs", "FindingDetailsXref",
        "VulnerabilityPublicationDate", "PatchPublicationDate", "Yes", "No", "Description", "Solution", "Details",
        CveExplanations.NotFoundKey, CveExplanations.ProductKey, CveExplanations.CwesKey, CveExplanations.DatesKey,
        CveExplanations.RansomwareKey, CveExplanations.StateKey, CveExplanations.RequiredActionKey,
        ExploitationSignalsSummary.UnknownKey,
        ExploitationSignalsSummary.StateKey(KevEntryState.Delisted),
        ExploitationSignalsSummary.StateKey(KevEntryState.DelistingHeld)
    ];

    public static IReadOnlyList<FindingDetailField> Fields(HostVulnerabilityRow row, string? hostName,
        Func<string, string> localize, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(row);
        var v = row.Source;
        var fields = new List<FindingDetailField>();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new FindingDetailField(localize(key), value.Trim()));
        }

        Add("Host", string.IsNullOrWhiteSpace(hostName) ? v.Host?.HostName : hostName);
        Add("Score", v.Score?.ToString("0.##", culture));
        Add("CVSS3", Cvss(v.Cvss3BaseScore, culture));
        Add("FindingDetailsCvss3Vector", v.Cvss3Vector);
        Add("Cvss", Cvss(v.CvssBaseScore, culture));
        Add("FindingDetailsCvssVector", v.CvssVector);
        Add("FindingDetailsVpr", Cvss(v.VprScore, culture));
        Add("ExploitAvailable", YesNo(v.ExploitAvaliable, localize));
        Add("FindingDetailsExploitCodeMaturity", v.ExploitCodeMaturity);
        Add("FindingDetailsExploitedByScanner", YesNo(v.ExploitedByScanner, localize));
        Add("FirstDetection", Instant(v.FirstDetection, culture));
        Add("LastDetection", Instant(v.LastDetection, culture));
        // Every stored finding was detected at least once; zero means the importer did not count.
        Add("DetectionCount", v.DetectionCount > 0 ? v.DetectionCount.ToString(culture) : null);
        Add("FixTeam", row.FixTeam);
        Add("Analyst", row.Analyst);
        Add("Technology", v.Technology);
        Add("CVEs", v.Cves);
        Add("FindingDetailsXref", v.Xref);
        Add("VulnerabilityPublicationDate", Date(v.VulnerabilityPublicationDate, culture));
        Add("PatchPublicationDate", Date(v.PatchPublicationDate, culture));

        return fields;
    }

    public static IReadOnlyList<FindingDetailSection> Sections(Vulnerability vulnerability, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(vulnerability);

        return new (string Key, string? Text)[]
            {
                ("Description", vulnerability.Description),
                ("Solution", vulnerability.Solution),
                ("Details", vulnerability.Details)
            }
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .Select(s => new FindingDetailSection(localize(s.Key), s.Text!.Trim()))
            .ToList();
    }

    private static string? Cvss(float? score, CultureInfo culture) =>
        score is { } value && !float.IsNaN(value) ? ((double)value).ToString("0.0", culture) : null;

    private static string? YesNo(bool? value, Func<string, string> localize) =>
        value is { } flag ? localize(flag ? "Yes" : "No") : null;

    /// <summary>As the grid shows it: stored value, no time-zone conversion; the CLR default means never set.</summary>
    internal static string? Instant(DateTime value, CultureInfo culture) =>
        value == default ? null : value.ToString("g", culture);

    internal static string? Date(DateTime? value, CultureInfo culture) =>
        value is { } date && date != default ? date.ToString("d", culture) : null;
}

/// <summary>Where one CVE's CISA KEV lookup stands.</summary>
public enum CveKevStatus
{
    /// <summary>The lookup has not answered yet.</summary>
    Loading = 0,

    /// <summary>The catalogue has an entry for the CVE (listed, delisted or with a held delisting).</summary>
    Found = 1,

    /// <summary>The catalogue answered and has no entry for the CVE.</summary>
    NotFound = 2,

    /// <summary>The catalogue could not be read; nothing is claimed about the CVE.</summary>
    Failed = 3
}

/// <summary>
/// The explanation of one CVE in the finding details dialog. Its text comes only from data NetRisk already holds —
/// the CISA KEV entry the server synchronized — and the NVD page is a link the user opens; nothing is invented when
/// the catalogue has no entry.
/// </summary>
public sealed record CveExplanation(string CveId, string NvdUrl, CveKevStatus Status)
{
    public string? Name { get; init; }
    public string? Summary { get; init; }
    public string? RequiredAction { get; init; }
    public IReadOnlyList<string> Facts { get; init; } = [];
    public string? Note { get; init; }

    public bool IsFound => Status == CveKevStatus.Found;
    public bool HasName => !string.IsNullOrWhiteSpace(Name);
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public bool HasRequiredAction => !string.IsNullOrWhiteSpace(RequiredAction);
    public bool HasFacts => Facts.Count > 0;
    public string FactsText => string.Join("\n", Facts);
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
}

/// <summary>The explanations once the lookup ended, and whether it failed.</summary>
public sealed record CveExplanationResult(IReadOnlyList<CveExplanation> Items, bool Failed);

/// <summary>Builds the CVE explanations of the finding details dialog and looks them up in the KEV catalogue.</summary>
public static class CveExplanations
{
    /// <summary>Up to this many CVEs are looked up one by one; above it the catalogue is read once and matched here,
    /// so a finding that lists two hundred CVEs costs one request rather than two hundred.</summary>
    public const int MaxSingleLookups = 10;

    public const string NotFoundKey = "FindingDetailsKevNotFound";
    public const string ProductKey = "FindingDetailsKevProductFMT";
    public const string CwesKey = "FindingDetailsKevCwesFMT";
    public const string DatesKey = "FindingDetailsKevDatesFMT";
    public const string RansomwareKey = "FindingDetailsKevRansomware";
    public const string StateKey = "FindingDetailsKevStateFMT";
    public const string RequiredActionKey = "KevRequiredAction";

    /// <summary>The CVE's NVD page, built by <see cref="global::Model.Vulnerability.CVEDetail"/> from a canonical id.</summary>
    public static string NvdUrl(string cveId) => new global::Model.Vulnerability.CVEDetail { Id = cveId }.HyperLink;

    /// <summary>The list shown while the lookup runs: each CVE with its NVD link and nothing claimed.</summary>
    public static IReadOnlyList<CveExplanation> Pending(IEnumerable<string> cves) =>
        cves.Select(c => new CveExplanation(c, NvdUrl(c), CveKevStatus.Loading)).ToList();

    /// <summary>
    /// Looks the CVEs up and builds their explanations. A failed lookup is not thrown: it comes back as every CVE
    /// <see cref="CveKevStatus.Failed"/> with <see cref="CveExplanationResult.Failed"/> set, and
    /// <paramref name="onError"/> sees the exception so the caller can log it.
    /// </summary>
    public static async Task<CveExplanationResult> LoadAsync(IExploitationSignalsService service,
        IReadOnlyList<string> cves, Func<string, string> localize, CultureInfo culture, Action<Exception>? onError = null)
    {
        if (cves.Count == 0) return new CveExplanationResult([], false);

        IReadOnlyDictionary<string, KevEntryDto> kev;
        try
        {
            kev = await LookUpAsync(service, cves);
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return new CveExplanationResult(
                cves.Select(c => new CveExplanation(c, NvdUrl(c), CveKevStatus.Failed)).ToList(), true);
        }

        return new CveExplanationResult(Build(cves, kev, localize, culture), false);
    }

    /// <summary>
    /// The KEV entry of each CVE that has one, keyed by canonical id. Runs on a pool thread: the REST client may do
    /// synchronous work before its first await, and the dialog must open and stay responsive while it answers.
    /// </summary>
    public static Task<IReadOnlyDictionary<string, KevEntryDto>> LookUpAsync(IExploitationSignalsService service,
        IReadOnlyList<string> cves)
    {
        ArgumentNullException.ThrowIfNull(service);
        var wanted = cves.Distinct(StringComparer.Ordinal).ToList();

        return Task.Run<IReadOnlyDictionary<string, KevEntryDto>>(async () =>
        {
            var entries = new List<KevEntryDto>();

            if (wanted.Count <= MaxSingleLookups)
                foreach (var cve in wanted) entries.AddRange(await service.GetKevEntriesAsync(cve) ?? []);
            else
                entries.AddRange(await service.GetKevEntriesAsync() ?? []);

            var wantedSet = new HashSet<string>(wanted, StringComparer.Ordinal);
            var found = new Dictionary<string, KevEntryDto>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                var id = CveIds.Normalize(entry.CveId);
                if (id != null && wantedSet.Contains(id)) found.TryAdd(id, entry);
            }

            return found;
        });
    }

    /// <summary>One explanation per CVE, in the order given: the KEV entry's text when there is one, otherwise a
    /// note that the catalogue has none and NVD holds the record.</summary>
    public static IReadOnlyList<CveExplanation> Build(IReadOnlyList<string> cves,
        IReadOnlyDictionary<string, KevEntryDto> kev, Func<string, string> localize, CultureInfo culture) =>
        cves.Select(cve => kev.TryGetValue(cve, out var entry)
                ? Explain(cve, entry, localize, culture)
                : new CveExplanation(cve, NvdUrl(cve), CveKevStatus.NotFound) { Note = localize(NotFoundKey) })
            .ToList();

    private static CveExplanation Explain(string cve, KevEntryDto entry, Func<string, string> localize,
        CultureInfo culture)
    {
        var facts = new List<string>();
        var absent = localize(ExploitationSignalsSummary.UnknownKey);

        var product = string.Join(" ", new[] { entry.VendorProject, entry.Product }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
        if (product.Length > 0) facts.Add(string.Format(culture, localize(ProductKey), product));

        var cwes = (entry.Cwes ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cwes.Count > 0) facts.Add(string.Format(culture, localize(CwesKey), string.Join(", ", cwes)));

        facts.Add(string.Format(culture, localize(DatesKey),
            FindingDetailsPresentation.Date(entry.DateAdded, culture) ?? absent,
            FindingDetailsPresentation.Date(entry.DueDate, culture) ?? absent));

        if (entry.KnownRansomwareUse) facts.Add(localize(RansomwareKey));

        var state = ExploitationSignalsSummary.State(entry);
        if (state != KevEntryState.Listed)
        {
            var since = FindingDetailsPresentation.Date(ExploitationSignalsSummary.StateDate(entry), culture) ?? absent;
            facts.Add(string.Format(culture, localize(StateKey),
                string.Format(culture, localize(ExploitationSignalsSummary.StateKey(state)), since)));
        }

        return new CveExplanation(cve, NvdUrl(cve), CveKevStatus.Found)
        {
            Name = Trimmed(entry.VulnerabilityName),
            Summary = Trimmed(entry.ShortDescription),
            RequiredAction = Trimmed(entry.RequiredAction) is { } action
                ? string.Format(culture, localize(RequiredActionKey), action)
                : null,
            Facts = facts
        };
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
