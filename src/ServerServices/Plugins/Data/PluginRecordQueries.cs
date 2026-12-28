using System.Globalization;
using Contracts.Data;
using Contracts.Importers;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model;

namespace ServerServices.Plugins.Data;

/// <summary>
/// The projections behind the plugin data reader (S79 D3.3, D3.4). Every column a plugin can receive is named here, once for
/// <c>summary</c> and once for <c>detail</c>, so a property added to an entity later reaches no plugin until somebody adds it
/// to the contract as well — which is why this never uses Mapster over an entity.
///
/// No method filters by entity: the context it is handed is already scoped, by the same global query filter every
/// controller reads through. The filters here are the typed ones of the queries. Each family's SQL is pinned for MariaDB by
/// <c>PluginRecordQueriesMariaDbTranslationTest</c>.
/// </summary>
internal static class PluginRecordQueries
{
    // --- risks -----------------------------------------------------------------------------------

    internal sealed class RiskRow
    {
        public int Id { get; init; }
        public string Subject { get; init; } = null!;
        public string Status { get; init; } = null!;
        public int? CategoryId { get; init; }
        public int? SourceId { get; init; }
        public int? EntityId { get; init; }
        public float? CurrentScore { get; init; }
        public int? BusinessRank { get; init; }
        public bool ReviewRequested { get; init; }
        public DateTime SubmittedAt { get; init; }
        public DateTime UpdatedAt { get; init; }
        public string? ReferenceId { get; init; }
        public string? ControlNumber { get; init; }
        public string? Assessment { get; init; }
        public string? ScenarioCause { get; init; }
        public string? ScenarioVulnerability { get; init; }
        public string? ScenarioCentralEvent { get; init; }
        public string? ScenarioConsequences { get; init; }
        public EvidenceConfidence? EvidenceConfidence { get; init; }
        public int? MitigationPercent { get; init; }
    }

    public static Task<List<PluginRiskRecord>> RisksAsync(NRDbContext db, PluginRiskQuery query, bool detail, int take,
        CancellationToken ct) =>
        ReadAsync(Project(db, Filter(db, query).Take(take), detail), row => Record(row, detail), ct);

    public static async Task<PluginRiskRecord?> RiskAsync(NRDbContext db, int id, bool detail, CancellationToken ct) =>
        (await ReadAsync(Project(db, db.Risks.AsNoTracking().Where(r => r.Id == id), detail), row => Record(row, detail), ct))
        .SingleOrDefault();

    internal static IQueryable<Risk> Filter(NRDbContext db, PluginRiskQuery query)
    {
        var risks = db.Risks.AsNoTracking();
        if (query.AfterId is { } after) risks = risks.Where(r => r.Id > after);
        if (query.Status is { } status) risks = risks.Where(r => r.Status == status);
        if (query.EntityId is { } entityId) risks = risks.Where(r => r.EntityId == entityId);
        if (query.UpdatedSince is { } since) risks = risks.Where(r => r.LastUpdate >= since);
        return risks.OrderBy(r => r.Id);
    }

    internal static IQueryable<RiskRow> Project(NRDbContext db, IQueryable<Risk> risks, bool detail) =>
        detail
            ? risks.Select(r => new RiskRow
            {
                Id = r.Id, Subject = r.Subject, Status = r.Status, CategoryId = r.Category, SourceId = r.Source,
                EntityId = r.EntityId, BusinessRank = r.BusinessRank, ReviewRequested = r.ReviewRequested,
                SubmittedAt = r.SubmissionDate, UpdatedAt = r.LastUpdate,
                CurrentScore = db.RiskScorings.Where(s => s.Id == r.Id).Max(s => (float?)(s.ResidualRisk ?? s.CalculatedRisk)),
                ReferenceId = r.ReferenceId, ControlNumber = r.ControlNumber, Assessment = r.Assessment,
                ScenarioCause = r.ScenarioCause, ScenarioVulnerability = r.ScenarioVulnerability,
                ScenarioCentralEvent = r.ScenarioCentralEvent, ScenarioConsequences = r.ScenarioConsequences,
                EvidenceConfidence = r.EvidenceConfidence,
                MitigationPercent = db.Mitigations.Where(m => m.RiskId == r.Id).Max(m => (int?)m.MitigationPercent)
            })
            : risks.Select(r => new RiskRow
            {
                Id = r.Id, Subject = r.Subject, Status = r.Status, CategoryId = r.Category, SourceId = r.Source,
                EntityId = r.EntityId, BusinessRank = r.BusinessRank, ReviewRequested = r.ReviewRequested,
                SubmittedAt = r.SubmissionDate, UpdatedAt = r.LastUpdate,
                CurrentScore = db.RiskScorings.Where(s => s.Id == r.Id).Max(s => (float?)(s.ResidualRisk ?? s.CalculatedRisk))
            });

    private static PluginRiskRecord Record(RiskRow row, bool detail) => new()
    {
        Id = row.Id, Subject = row.Subject, Status = row.Status, CategoryId = row.CategoryId, SourceId = row.SourceId,
        EntityId = row.EntityId, CurrentScore = Score(row.CurrentScore), BusinessRank = row.BusinessRank,
        ReviewRequested = row.ReviewRequested, SubmittedAt = row.SubmittedAt, UpdatedAt = row.UpdatedAt,
        Detail = !detail
            ? null
            : new PluginRiskDetail
            {
                ReferenceId = row.ReferenceId, ControlNumber = row.ControlNumber, Assessment = row.Assessment,
                ScenarioCause = row.ScenarioCause, ScenarioVulnerability = row.ScenarioVulnerability,
                ScenarioCentralEvent = row.ScenarioCentralEvent, ScenarioConsequences = row.ScenarioConsequences,
                EvidenceConfidence = row.EvidenceConfidence?.ToString(), HasMitigation = row.MitigationPercent is not null,
                MitigationPercent = row.MitigationPercent
            }
    };

    // --- vulnerabilities -------------------------------------------------------------------------

    internal sealed class VulnerabilityRow
    {
        public int Id { get; init; }
        public string Title { get; init; } = null!;
        public string? Severity { get; init; }
        public double? Score { get; init; }
        public float? CvssBaseScore { get; init; }
        public ushort Status { get; init; }
        public int? HostId { get; init; }
        public int? EntityId { get; init; }
        public DateTime FirstDetection { get; init; }
        public DateTime LastDetection { get; init; }
        public int DetectionCount { get; init; }
        public string? Cves { get; init; }
        public bool? ExploitAvailable { get; init; }
        public string? Description { get; init; }
        public string? Solution { get; init; }
        public string? Technology { get; init; }
        public string? CvssVector { get; init; }
        public DateTime? PatchPublishedAt { get; init; }
        public DateTime? VulnerabilityPublishedAt { get; init; }
        public string? ThreatIntensity { get; init; }
        public string? ThreatRecency { get; init; }
        public string? ThreatSources { get; init; }
    }

    public static Task<List<PluginVulnerabilityRecord>> VulnerabilitiesAsync(NRDbContext db, PluginVulnerabilityQuery query,
        bool detail, int take, CancellationToken ct) =>
        ReadAsync(Project(Filter(db, query).Take(take), detail), row => Record(row, detail), ct);

    public static async Task<PluginVulnerabilityRecord?> VulnerabilityAsync(NRDbContext db, int id, bool detail,
        CancellationToken ct) =>
        (await ReadAsync(Project(db.Vulnerabilities.AsNoTracking().Where(v => v.Id == id), detail), row => Record(row, detail), ct))
        .SingleOrDefault();

    internal static IQueryable<Vulnerability> Filter(NRDbContext db, PluginVulnerabilityQuery query)
    {
        var findings = db.Vulnerabilities.AsNoTracking();
        if (query.AfterId is { } after) findings = findings.Where(v => v.Id > after);
        if (query.Status is { } status)
            findings = StatusNumber(status) is { } number and >= ushort.MinValue and <= ushort.MaxValue
                ? WhereStatus(findings, (ushort)number)
                : findings.Where(v => false);
        if (query.EntityId is { } entityId) findings = findings.Where(v => v.EntityId == entityId);
        if (query.HostId is { } hostId) findings = findings.Where(v => v.HostId == hostId);
        if (query.DetectedSince is { } since) findings = findings.Where(v => v.LastDetection >= since);
        if (query.MinimumSeverity is { } minimum and > NormalizedSeverity.None) findings = WhereSeverity(findings, minimum);
        return findings.OrderBy(v => v.Id);
    }

    private static IQueryable<Vulnerability> WhereStatus(IQueryable<Vulnerability> findings, ushort status) =>
        findings.Where(v => v.Status == status);

    /// <summary>
    /// By the spelling when the table knows it, and by the CVSS base score when it does not: the order
    /// <see cref="PluginSeverityScale.Of"/> reads a record in, so a filtered list and the severity on it agree.
    /// </summary>
    private static IQueryable<Vulnerability> WhereSeverity(IQueryable<Vulnerability> findings, NormalizedSeverity minimum)
    {
        var matching = PluginSeverityScale.AtLeast(minimum).ToList();
        var known = PluginSeverityScale.Known.ToList();
        var floor = PluginSeverityScale.CvssFloor(minimum);

        // Low starts above zero, the other bands at their floor.
        return minimum == NormalizedSeverity.Low
            ? findings.Where(v => (v.Severity != null && matching.Contains(v.Severity.Trim().ToLower())) ||
                                  ((v.Severity == null || !known.Contains(v.Severity.Trim().ToLower())) &&
                                   (v.Cvss3BaseScore ?? v.CvssBaseScore) > floor))
            : findings.Where(v => (v.Severity != null && matching.Contains(v.Severity.Trim().ToLower())) ||
                                  ((v.Severity == null || !known.Contains(v.Severity.Trim().ToLower())) &&
                                   (v.Cvss3BaseScore ?? v.CvssBaseScore) >= floor));
    }

    internal static IQueryable<VulnerabilityRow> Project(IQueryable<Vulnerability> findings, bool detail) =>
        detail
            ? findings.Select(v => new VulnerabilityRow
            {
                Id = v.Id, Title = v.Title, Severity = v.Severity, Score = v.Score,
                CvssBaseScore = v.Cvss3BaseScore ?? v.CvssBaseScore, Status = v.Status, HostId = v.HostId, EntityId = v.EntityId,
                FirstDetection = v.FirstDetection, LastDetection = v.LastDetection, DetectionCount = v.DetectionCount,
                Cves = v.Cves, ExploitAvailable = v.ExploitAvaliable,
                Description = v.Description, Solution = v.Solution, Technology = v.Technology,
                CvssVector = v.Cvss3Vector ?? v.CvssVector, PatchPublishedAt = v.PatchPublicationDate,
                VulnerabilityPublishedAt = v.VulnerabilityPublicationDate, ThreatIntensity = v.ThreatIntensity,
                ThreatRecency = v.ThreatRecency, ThreatSources = v.ThreatSources
            })
            : findings.Select(v => new VulnerabilityRow
            {
                Id = v.Id, Title = v.Title, Severity = v.Severity, Score = v.Score,
                CvssBaseScore = v.Cvss3BaseScore ?? v.CvssBaseScore, Status = v.Status, HostId = v.HostId, EntityId = v.EntityId,
                FirstDetection = v.FirstDetection, LastDetection = v.LastDetection, DetectionCount = v.DetectionCount,
                Cves = v.Cves, ExploitAvailable = v.ExploitAvaliable
            });

    private static PluginVulnerabilityRecord Record(VulnerabilityRow row, bool detail) => new()
    {
        Id = row.Id, Title = row.Title, Severity = PluginSeverityScale.Of(row.Severity, row.CvssBaseScore), Score = row.Score,
        CvssBaseScore = Score(row.CvssBaseScore), Status = StatusName(row.Status), HostId = row.HostId, EntityId = row.EntityId,
        FirstDetectedAt = row.FirstDetection, LastDetectedAt = row.LastDetection, DetectionCount = row.DetectionCount,
        Cves = (row.Cves ?? string.Empty).Split([',', ';', '|', ' ', '\t', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        ExploitAvailable = row.ExploitAvailable,
        Detail = !detail
            ? null
            : new PluginVulnerabilityDetail
            {
                Description = row.Description, Solution = row.Solution, Technology = row.Technology, CvssVector = row.CvssVector,
                PatchPublishedAt = row.PatchPublishedAt, VulnerabilityPublishedAt = row.VulnerabilityPublishedAt,
                ThreatIntensity = row.ThreatIntensity, ThreatRecency = row.ThreatRecency, ThreatSources = row.ThreatSources
            }
    };

    // --- incidents -------------------------------------------------------------------------------

    internal sealed class IncidentRow
    {
        public int Id { get; init; }
        public int Year { get; init; }
        public int Sequence { get; init; }
        public string Name { get; init; } = null!;
        public int Status { get; init; }
        public IncidentSeverity? Severity { get; init; }
        public IncidentKind Kind { get; init; }
        public string? Category { get; init; }
        public int? EntityId { get; init; }
        public int? ImpactedEntityId { get; init; }
        public DateTime ReportedAt { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? StartedAt { get; init; }
        public DateTime? ResolvedAt { get; init; }
        public TimeSpan? Duration { get; init; }
        public string? Description { get; init; }
        public string? Impact { get; init; }
        public string? Cause { get; init; }
        public string? Solution { get; init; }
        public string? Recommendations { get; init; }
    }

    public static Task<List<PluginIncidentRecord>> IncidentsAsync(NRDbContext db, PluginIncidentQuery query, bool detail,
        int take, CancellationToken ct) =>
        ReadAsync(Project(Filter(db, query).Take(take), detail), row => Record(row, detail), ct);

    public static async Task<PluginIncidentRecord?> IncidentAsync(NRDbContext db, int id, bool detail, CancellationToken ct) =>
        (await ReadAsync(Project(db.Incidents.AsNoTracking().Where(i => i.Id == id), detail), row => Record(row, detail), ct))
        .SingleOrDefault();

    internal static IQueryable<Incident> Filter(NRDbContext db, PluginIncidentQuery query)
    {
        var incidents = db.Incidents.AsNoTracking();
        if (query.AfterId is { } after) incidents = incidents.Where(i => i.Id > after);
        if (query.Status is { } status)
            incidents = StatusNumber(status) is { } number
                ? incidents.Where(i => i.Status == number)
                : incidents.Where(i => false);
        if (query.EntityId is { } entityId) incidents = incidents.Where(i => i.EntityId == entityId);
        if (query.ReportedSince is { } since) incidents = incidents.Where(i => i.ReportDate >= since);
        if (query.MinimumSeverity is { } minimum and > NormalizedSeverity.None)
        {
            // Listed rather than compared: the two enums share their numbers, and this says so in one place.
            var severities = Enum.GetValues<IncidentSeverity>().Where(s => Severity(s) >= minimum).ToList();
            incidents = incidents.Where(i => i.Severity != null && severities.Contains(i.Severity.Value));
        }

        return incidents.OrderBy(i => i.Id);
    }

    internal static IQueryable<IncidentRow> Project(IQueryable<Incident> incidents, bool detail) =>
        detail
            ? incidents.Select(i => new IncidentRow
            {
                Id = i.Id, Year = i.Year, Sequence = i.Sequence, Name = i.Name, Status = i.Status, Severity = i.Severity,
                Kind = i.Kind, Category = i.Category, EntityId = i.EntityId, ImpactedEntityId = i.ImpactedEntityId,
                ReportedAt = i.ReportDate, CreatedAt = i.CreationDate, StartedAt = i.StartDate, ResolvedAt = i.ResolvedAt,
                Duration = i.Duration,
                Description = i.Description, Impact = i.Impact, Cause = i.Cause, Solution = i.Solution,
                Recommendations = i.Recommendations
            })
            : incidents.Select(i => new IncidentRow
            {
                Id = i.Id, Year = i.Year, Sequence = i.Sequence, Name = i.Name, Status = i.Status, Severity = i.Severity,
                Kind = i.Kind, Category = i.Category, EntityId = i.EntityId, ImpactedEntityId = i.ImpactedEntityId,
                ReportedAt = i.ReportDate, CreatedAt = i.CreationDate, StartedAt = i.StartDate, ResolvedAt = i.ResolvedAt,
                Duration = i.Duration
            });

    private static PluginIncidentRecord Record(IncidentRow row, bool detail) => new()
    {
        Id = row.Id, Year = row.Year, Sequence = row.Sequence, Name = row.Name, Status = StatusName(row.Status),
        Severity = row.Severity is { } severity ? Severity(severity) : null, Kind = row.Kind.ToString(), Category = row.Category,
        EntityId = row.EntityId, ImpactedEntityId = row.ImpactedEntityId, ReportedAt = row.ReportedAt, CreatedAt = row.CreatedAt,
        StartedAt = row.StartedAt, ResolvedAt = row.ResolvedAt, Duration = row.Duration,
        Detail = !detail
            ? null
            : new PluginIncidentDetail
            {
                Description = row.Description, Impact = row.Impact, Cause = row.Cause, Solution = row.Solution,
                Recommendations = row.Recommendations
            }
    };

    private static NormalizedSeverity Severity(IncidentSeverity severity) => severity switch
    {
        IncidentSeverity.Low => NormalizedSeverity.Low,
        IncidentSeverity.Medium => NormalizedSeverity.Medium,
        IncidentSeverity.High => NormalizedSeverity.High,
        IncidentSeverity.Critical => NormalizedSeverity.Critical,
        _ => NormalizedSeverity.None
    };

    // --- hosts -----------------------------------------------------------------------------------

    internal sealed class HostRow
    {
        public int Id { get; init; }
        public string? HostName { get; init; }
        public string? Os { get; init; }
        public short Status { get; init; }
        public int? EntityId { get; init; }
        public DateTime RegisteredAt { get; init; }
        public DateTime? LastVerifiedAt { get; init; }
        public string? Source { get; init; }
        public string? Ip { get; init; }
        public string? Fqdn { get; init; }
    }

    public static Task<List<PluginHostRecord>> HostsAsync(NRDbContext db, PluginHostQuery query, bool detail, int take,
        CancellationToken ct) =>
        ReadAsync(Project(Filter(db, query).Take(take), detail), row => Record(row, detail), ct);

    public static async Task<PluginHostRecord?> HostAsync(NRDbContext db, int id, bool detail, CancellationToken ct) =>
        (await ReadAsync(Project(db.Hosts.AsNoTracking().Where(h => h.Id == id), detail), row => Record(row, detail), ct))
        .SingleOrDefault();

    internal static IQueryable<Host> Filter(NRDbContext db, PluginHostQuery query)
    {
        var hosts = db.Hosts.AsNoTracking();
        if (query.AfterId is { } after) hosts = hosts.Where(h => h.Id > after);
        if (query.Status is { } status)
            hosts = StatusNumber(status) is { } number and >= short.MinValue and <= short.MaxValue
                ? WhereStatus(hosts, (short)number)
                : hosts.Where(h => false);
        if (query.EntityId is { } entityId) hosts = hosts.Where(h => h.EntityId == entityId);
        if (query.VerifiedSince is { } since) hosts = hosts.Where(h => h.LastVerificationDate >= since);
        return hosts.OrderBy(h => h.Id);
    }

    private static IQueryable<Host> WhereStatus(IQueryable<Host> hosts, short status) => hosts.Where(h => h.Status == status);

    internal static IQueryable<HostRow> Project(IQueryable<Host> hosts, bool detail) =>
        detail
            ? hosts.Select(h => new HostRow
            {
                Id = h.Id, HostName = h.HostName, Os = h.Os, Status = h.Status, EntityId = h.EntityId,
                RegisteredAt = h.RegistrationDate, LastVerifiedAt = h.LastVerificationDate, Source = h.Source,
                Ip = h.Ip, Fqdn = h.Fqdn
            })
            : hosts.Select(h => new HostRow
            {
                Id = h.Id, HostName = h.HostName, Os = h.Os, Status = h.Status, EntityId = h.EntityId,
                RegisteredAt = h.RegistrationDate, LastVerifiedAt = h.LastVerificationDate, Source = h.Source
            });

    private static PluginHostRecord Record(HostRow row, bool detail) => new()
    {
        Id = row.Id, HostName = row.HostName, OperatingSystem = row.Os, Status = StatusName(row.Status), EntityId = row.EntityId,
        RegisteredAt = row.RegisteredAt, LastVerifiedAt = row.LastVerifiedAt, Source = row.Source,
        Detail = detail ? new PluginHostDetail { IpAddress = row.Ip, Fqdn = row.Fqdn } : null
    };

    // --- shared ----------------------------------------------------------------------------------

    private static async Task<List<TRecord>> ReadAsync<TRow, TRecord>(IQueryable<TRow> rows, Func<TRow, TRecord> record,
        CancellationToken ct) => (await rows.ToListAsync(ct)).Select(record).ToList();

    /// <summary>The host's name for a status, or its number when it has none.</summary>
    internal static string StatusName(int status) =>
        Enum.IsDefined((IntStatus)status) ? ((IntStatus)status).ToString() : status.ToString(CultureInfo.InvariantCulture);

    /// <summary>What <see cref="StatusName"/> gave back as a number; null when it is no status, which matches nothing.</summary>
    internal static int? StatusNumber(string status)
    {
        var text = status.Trim();
        if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) return number;
        return Enum.GetValues<IntStatus>().Where(s => string.Equals(s.ToString(), text, StringComparison.OrdinalIgnoreCase))
            .Select(s => (int?)s).FirstOrDefault();
    }

    /// <summary>A stored single as the decimal it was written as, not as its nearest double.</summary>
    private static double? Score(float? value) => value is { } score ? Math.Round((double)score, 4) : null;
}
