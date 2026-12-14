using System;
using System.Collections.Generic;
using Model.Assessments;

namespace Model.Entities;

/// <summary>
/// Which entities carry documentation files and the limits on them (T504), shared by the server, which
/// enforces them, and the desktop client, which checks them first so the user gets a clear message instead
/// of a refused upload. The client's check is a convenience; the server's is the control.
/// </summary>
public static class EntityDocumentPolicy
{
    /// <summary>The definition name of a business process in <c>EntitiesConfiguration.yaml</c>.</summary>
    public const string BusinessProcessDefinition = "businessProcess";

    /// <summary>Largest document accepted: 20 MiB, the bound assessment evidence already uses.</summary>
    public const long MaxDocumentBytes = 20L * 1024 * 1024;

    /// <summary>Most documents one entity may carry.</summary>
    public const int MaxDocumentsPerEntity = 50;

    /// <summary>
    /// The definitions whose entities may carry documents. Only business processes: the generalisation to
    /// every type is one entry here, but it would put documents on people and teams, whose files are personal
    /// data with an LGPD review of their own, so it is left as a decision rather than a default.
    /// </summary>
    public static readonly IReadOnlySet<string> DocumentableDefinitions =
        new HashSet<string>(StringComparer.Ordinal) { BusinessProcessDefinition };

    /// <summary>Whether an entity of <paramref name="definitionName"/> may carry documents.</summary>
    public static bool IsDocumentable(string? definitionName) =>
        definitionName is not null && DocumentableDefinitions.Contains(definitionName);

    /// <summary>Whether a file of <paramref name="bytes"/> bytes may be attached: not empty, not over the cap.</summary>
    public static bool IsSizeAccepted(long bytes) => bytes > 0 && bytes <= MaxDocumentBytes;

    /// <summary>
    /// The name a document is stored under: its last path segment, without control characters, cut to the
    /// width of <c>nr_files.name</c> keeping the extension. Null when nothing usable is left. The same rule as
    /// assessment evidence, so both upload routes store names the same way.
    /// </summary>
    public static string? NormalizeFileName(string? name) => AssessmentEvidencePolicy.NormalizeFileName(name);
}
