using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Model.Authentication;
using Model.Plugins;

namespace ServerServices.Plugins.Manifest;

/// <summary>
/// The capability rules of manifest schema 1 shared by the reader and the approval service (S79 D1.3, D1.4): the host
/// caps, the host-name rule, narrowing (a grant is always ⊆ the request) and the canonical JSON grants are stored as.
/// </summary>
public static partial class PluginCapabilityRules
{
    public const int HostMaxRows = 500;
    public const int DefaultMaxRows = 100;
    public const int MaxHosts = 5;
    public const int MaxEntityIds = 50;
    public const string SummaryFieldSet = "summary";
    public const string DetailFieldSet = "detail";
    public const string SelfSubject = "self";

    /// <summary>The capability interfaces <c>provides</c> may list (S79 D1.3). Not a grant: checked at load.</summary>
    public static readonly IReadOnlyList<string> ProvidesVocabulary =
    [
        "uiExtension", "secretVault", "integrationConnector", "vulnerabilityImporter", "deduplicationStrategy",
        "faceId", "model", "vulnerabilityClassification"
    ];

    /// <summary>The data families a window source may read.</summary>
    public static readonly IReadOnlyList<string> SourceFamilies = ["risks", "vulnerabilities", "incidents", "hosts", "permissions"];

    /// <summary>The capability whose grant a source reading <paramref name="family"/> needs.</summary>
    public static string FamilyCapability(string family) => family switch
    {
        "risks" => PluginCapabilityIds.RisksRead,
        "vulnerabilities" => PluginCapabilityIds.VulnerabilitiesRead,
        "incidents" => PluginCapabilityIds.IncidentsRead,
        "hosts" => PluginCapabilityIds.HostsRead,
        "permissions" => PluginCapabilityIds.PermissionsRead,
        _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Not a data family.")
    };

    /// <summary>
    /// The permission of the module whose records <paramref name="capability"/> reads, or null for a capability that reads
    /// no module's records. The reader decides by it and the window catalogue hides by it, so the two cannot disagree.
    /// </summary>
    public static string? ModulePermission(string capability) => capability switch
    {
        PluginCapabilityIds.RisksRead => ModulePermissions.For(ApplicationModule.Risks),
        PluginCapabilityIds.VulnerabilitiesRead => ModulePermissions.For(ApplicationModule.Vulnerabilities),
        PluginCapabilityIds.IncidentsRead => ModulePermissions.For(ApplicationModule.Incidents),
        PluginCapabilityIds.HostsRead => ModulePermissions.For(ApplicationModule.Hosts),
        _ when !PluginCapabilityIds.IsRecordRead(capability) => null,
        _ => throw new ArgumentOutOfRangeException(nameof(capability), capability, "No module is declared for this data family.")
    };

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex DnsLabel();

    /// <summary>
    /// The normalised name, or null with <paramref name="problem"/> set: an exact DNS name with at least two labels, no
    /// wildcard, no IP literal, no scheme or path, no port other than 443, never <c>localhost</c> (S79 D1.4).
    /// </summary>
    public static string? NormaliseHost(string? value, out string? problem)
    {
        problem = null;
        var host = (value ?? string.Empty).Trim().ToLowerInvariant();

        if (host.Length == 0) return Fail("an empty host name", out problem);
        if (host.Contains("://", StringComparison.Ordinal) || host.Contains('/') || host.Contains('@'))
            return Fail($"'{value}' is not a bare host name (no scheme, path or user)", out problem);
        if (host.Contains('*')) return Fail($"'{value}' is a wildcard; only exact host names are allowed", out problem);

        if (host.StartsWith('[') || IPAddress.TryParse(host, out _))
            return Fail($"'{value}' is an IP literal; only host names are allowed", out problem);

        var colon = host.LastIndexOf(':');
        if (colon >= 0)
        {
            if (host[(colon + 1)..] != "443")
                return Fail($"'{value}' names a port other than 443", out problem);
            host = host[..colon];
            if (IPAddress.TryParse(host, out _)) return Fail($"'{value}' is an IP literal; only host names are allowed", out problem);
        }

        host = host.TrimEnd('.');
        if (host.Length is 0 or > 253) return Fail($"'{value}' is not a valid host name", out problem);

        var labels = host.Split('.');
        if (labels.Length < 2) return Fail($"'{value}' is a single-label name; use a fully qualified name", out problem);
        if (labels.Any(l => !DnsLabel().IsMatch(l))) return Fail($"'{value}' is not a valid host name", out problem);
        if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
            return Fail($"'{value}' is localhost", out problem);
        if (labels.All(l => l.All(char.IsAsciiDigit)))
            return Fail($"'{value}' is an IP literal; only host names are allowed", out problem);

        return host;
    }

    private static string? Fail(string message, out string? problem)
    {
        problem = message;
        return null;
    }

    /// <summary>
    /// Whether <paramref name="granted"/> is within <paramref name="requested"/> for <paramref name="capability"/>, or why
    /// not. An administrator may only narrow: a subset of a list, <c>summary</c> for <c>detail</c>, a lower
    /// <c>maxRows</c>, and an entity restriction (which only narrows) on a data read.
    /// </summary>
    public static string? WideningReason(string capability, PluginCapabilityParameters requested,
        PluginCapabilityParameters granted)
    {
        switch (capability)
        {
            case PluginCapabilityIds.UiNavigation:
                return Subset("items", granted.Items, requested.Items) ?? NoneOf(granted, "items");
            case PluginCapabilityIds.UiWindows:
                return Subset("windows", granted.Windows, requested.Windows) ??
                       Subset("linkHosts", granted.LinkHosts, requested.LinkHosts) ?? NoneOf(granted, "windows", "linkHosts");
            case PluginCapabilityIds.NetOutbound:
                return Subset("hosts", granted.Hosts, requested.Hosts) ?? NoneOf(granted, "hosts");
            case PluginCapabilityIds.PermissionsRead:
                if (granted.Subject is not null && granted.Subject != SelfSubject) return "subject can only be 'self'";
                return NoneOf(granted, "subject");
            default:
                if (!PluginCapabilityIds.IsRecordRead(capability)) return "the capability is not known to this host";
                if (granted.FieldSet is not null && granted.FieldSet != SummaryFieldSet && granted.FieldSet != DetailFieldSet)
                    return "fieldSet must be 'summary' or 'detail'";
                if (granted.FieldSet == DetailFieldSet && requested.FieldSet != DetailFieldSet)
                    return "fieldSet 'detail' widens a 'summary' request";
                if (granted.MaxRows is { } rows && (rows < 1 || rows > (requested.MaxRows ?? DefaultMaxRows)))
                    return $"maxRows must be between 1 and {requested.MaxRows ?? DefaultMaxRows}";
                if (granted.EntityIds is { } ids &&
                    (ids.Count == 0 || ids.Count > MaxEntityIds || ids.Any(i => i <= 0) || ids.Distinct().Count() != ids.Count))
                    return $"entityIds must list between 1 and {MaxEntityIds} distinct entity ids";
                return NoneOf(granted, "fieldSet", "maxRows", "entityIds");
        }
    }

    /// <summary>The grant an omitted parameter list stands for: exactly the request.</summary>
    public static PluginCapabilityParameters Complete(string capability, PluginCapabilityParameters requested,
        PluginCapabilityParameters? granted)
    {
        if (granted is null) return Clone(requested);

        var complete = Clone(granted);
        switch (capability)
        {
            case PluginCapabilityIds.UiNavigation:
                complete.Items ??= requested.Items?.ToList();
                break;
            case PluginCapabilityIds.UiWindows:
                complete.Windows ??= requested.Windows?.ToList();
                complete.LinkHosts ??= requested.LinkHosts?.ToList();
                break;
            case PluginCapabilityIds.NetOutbound:
                complete.Hosts ??= requested.Hosts?.ToList();
                break;
            case PluginCapabilityIds.PermissionsRead:
                complete.Subject ??= requested.Subject;
                break;
            default:
                complete.FieldSet ??= requested.FieldSet;
                complete.MaxRows ??= requested.MaxRows;
                break;
        }

        return complete;
    }

    /// <summary>
    /// What a grant of the previous installation is worth for the new request: the intersection, so an upgrade never
    /// keeps more than it asks for again (S79 D2.5). Null when nothing of the old grant applies.
    /// </summary>
    public static PluginCapabilityParameters Intersect(string capability, PluginCapabilityParameters granted,
        PluginCapabilityParameters requested)
    {
        var result = Clone(requested);
        switch (capability)
        {
            case PluginCapabilityIds.UiNavigation:
                result.Items = Intersection(requested.Items, granted.Items);
                break;
            case PluginCapabilityIds.UiWindows:
                result.Windows = Intersection(requested.Windows, granted.Windows);
                result.LinkHosts = Intersection(requested.LinkHosts, granted.LinkHosts);
                break;
            case PluginCapabilityIds.NetOutbound:
                result.Hosts = Intersection(requested.Hosts, granted.Hosts);
                break;
            case PluginCapabilityIds.PermissionsRead:
                break;
            default:
                if (granted.FieldSet == SummaryFieldSet) result.FieldSet = SummaryFieldSet;
                result.MaxRows = Math.Min(requested.MaxRows ?? DefaultMaxRows, granted.MaxRows ?? DefaultMaxRows);
                result.EntityIds = granted.EntityIds?.ToList();
                break;
        }

        return result;
    }

    /// <summary>Canonical JSON: members in ordinal order, lists as given, absent members omitted.</summary>
    public static string Canonical(PluginCapabilityParameters? parameters)
    {
        if (parameters is null) return "{}";

        var members = new SortedDictionary<string, object>(StringComparer.Ordinal);
        if (parameters.EntityIds is { } entityIds) members["entityIds"] = entityIds;
        if (parameters.FieldSet is { } fieldSet) members["fieldSet"] = fieldSet;
        if (parameters.Hosts is { } hosts) members["hosts"] = hosts;
        if (parameters.Items is { } items) members["items"] = items;
        if (parameters.LinkHosts is { } linkHosts) members["linkHosts"] = linkHosts;
        if (parameters.MaxRows is { } maxRows) members["maxRows"] = maxRows;
        if (parameters.Subject is { } subject) members["subject"] = subject;
        if (parameters.Windows is { } windows) members["windows"] = windows;

        return JsonSerializer.Serialize(members);
    }

    public static PluginCapabilityParameters? FromCanonical(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        return JsonSerializer.Deserialize<PluginCapabilityParameters>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    public static PluginCapabilityParameters Clone(PluginCapabilityParameters source) => new()
    {
        Items = source.Items?.ToList(),
        Windows = source.Windows?.ToList(),
        LinkHosts = source.LinkHosts?.ToList(),
        FieldSet = source.FieldSet,
        MaxRows = source.MaxRows,
        EntityIds = source.EntityIds?.ToList(),
        Subject = source.Subject,
        Hosts = source.Hosts?.ToList()
    };

    private static List<string>? Intersection(List<string>? requested, List<string>? granted) =>
        requested?.Where(r => granted?.Contains(r, StringComparer.Ordinal) == true).ToList();

    private static string? Subset(string name, List<string>? granted, List<string>? requested)
    {
        if (granted is null) return null;
        if (granted.Distinct(StringComparer.Ordinal).Count() != granted.Count) return $"{name} lists a value twice";

        var extra = granted.FirstOrDefault(g => requested?.Contains(g, StringComparer.Ordinal) != true);
        return extra is null ? null : $"{name} '{extra}' was not requested";
    }

    /// <summary>A parameter that does not belong to the capability is a widening by definition: it was never requested.</summary>
    private static string? NoneOf(PluginCapabilityParameters granted, params string[] allowed)
    {
        var present = new List<string>();
        if (granted.Items is not null) present.Add("items");
        if (granted.Windows is not null) present.Add("windows");
        if (granted.LinkHosts is not null) present.Add("linkHosts");
        if (granted.FieldSet is not null) present.Add("fieldSet");
        if (granted.MaxRows is not null) present.Add("maxRows");
        if (granted.EntityIds is not null) present.Add("entityIds");
        if (granted.Subject is not null) present.Add("subject");
        if (granted.Hosts is not null) present.Add("hosts");

        var foreign = present.FirstOrDefault(p => !allowed.Contains(p));
        return foreign is null ? null : string.Format(CultureInfo.InvariantCulture, "{0} does not apply to this capability", foreign);
    }
}
