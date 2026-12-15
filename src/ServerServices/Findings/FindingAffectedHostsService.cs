using System.Linq.Expressions;
using DAL;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Findings;

/// <summary>
/// The hosts showing one vulnerability (M82, T530, S70). One grouped query over the scoped findings inner-joined to the
/// scoped hosts: the join, not the finding's own entity, is what keeps a host outside the caller's scope out of the list
/// and the counts. Sorted and paged in SQL; the page's assignee names are a second, page-bounded query.
/// </summary>
public class FindingAffectedHostsService(ILogger logger, IDalService dalService)
    : ServiceBase(logger, dalService), IFindingAffectedHostsService
{
    public async Task<AffectedHostsPage> GetAffectedHostsAsync(AffectedHostsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (AffectedHostsRules.Problem(query.Kind, query.Value, query.Source) is { } problem)
            throw new InvalidParameterException(problem.Parameter, problem.Reason);
        var kind = AffectedHostsRules.CanonicalKind(query.Kind)!;
        // Bounded so that the offset (page - 1) * pageSize cannot overflow into a negative Skip.
        if (query.Page is < 1 or > int.MaxValue / AffectedHostsRules.MaxPageSize)
            throw new InvalidParameterException("page", "The page starts at 1.");
        if (query.PageSize is < 1 or > AffectedHostsRules.MaxPageSize)
            throw new InvalidParameterException("pageSize", $"The page size must be 1 to {AffectedHostsRules.MaxPageSize}.");
        var (sortField, descending) = ParseSort(query.Sort);

        var value = kind == AffectedHostsRules.Cve ? query.Value!.Trim().ToUpperInvariant() : query.Value!.Trim();
        var source = string.IsNullOrWhiteSpace(query.Source) ? null : query.Source.Trim();

        await using var dbContext = DalService.GetContext();

        var findings = dbContext.Vulnerabilities.AsNoTracking().Where(Matching(kind, value));
        if (source is not null) findings = findings.Where(v => v.ImportSource == source);
        if (!query.IncludeClosed)
            findings = findings.Where(v => v.LifecycleStatus == FindingStatus.Active || v.LifecycleStatus == FindingStatus.Verified);

        // Both sets carry the entity-scope query filter; the inner join drops a finding whose host is out of scope.
        var rows = from v in findings
            join h in dbContext.Hosts.AsNoTracking() on v.HostId equals (int?)h.Id
            select new MatchRow
            {
                HostId = h.Id, HostName = h.HostName, Ip = h.Ip, Severity = v.Severity, Lifecycle = v.LifecycleStatus,
                FirstDetection = v.FirstDetection, LastDetection = v.LastDetection,
                Analyst = v.Analyst != null ? v.Analyst.Name : null
            };

        var hosts = rows
            .GroupBy(r => new { r.HostId, r.HostName, r.Ip })
            .Select(g => new HostRow
            {
                HostId = g.Key.HostId, HostName = g.Key.HostName, Ip = g.Key.Ip, Findings = g.Count(),
                OpenFindings = g.Sum(r => r.Lifecycle == FindingStatus.Active || r.Lifecycle == FindingStatus.Verified ? 1 : 0),
                // The 0-4 scale as stored; anything else counts as 0, as the host summary (S38 §5.3) counts it.
                SeverityRank = g.Max(r => r.Severity == "4" ? 4 : r.Severity == "3" ? 3 : r.Severity == "2" ? 2 : r.Severity == "1" ? 1 : 0),
                Lifecycle = g.Min(r => (int)r.Lifecycle),
                FirstDetection = g.Min(r => r.FirstDetection),
                LastDetection = g.Max(r => r.LastDetection)
            });

        var totalHosts = await hosts.CountAsync(ct);
        var totalFindings = totalHosts == 0 ? 0 : await rows.CountAsync(ct);

        var page = totalHosts == 0
            ? []
            : await Sorted(hosts, sortField, descending)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(ct);

        var pageIds = page.Select(h => h.HostId).ToList();
        var assignees = pageIds.Count == 0
            ? []
            : await rows.Where(r => pageIds.Contains(r.HostId) && r.Analyst != null)
                .Select(r => new { r.HostId, r.Analyst })
                .Distinct()
                .ToListAsync(ct);

        return new AffectedHostsPage
        {
            Kind = kind, Value = value, Source = source, IncludeClosed = query.IncludeClosed,
            TotalHosts = totalHosts, TotalFindings = totalFindings, Page = query.Page, PageSize = query.PageSize,
            Sort = (descending ? "-" : "") + sortField,
            Items = page.Select(h => new AffectedHostDto
            {
                HostId = h.HostId, HostName = h.HostName, Ip = h.Ip, Findings = h.Findings, OpenFindings = h.OpenFindings,
                Severity = h.SeverityRank.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Lifecycle = (FindingStatus)h.Lifecycle, FirstDetection = h.FirstDetection, LastDetection = h.LastDetection,
                Assignees = assignees.Where(a => a.HostId == h.HostId).Select(a => a.Analyst!)
                    .Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList()
            }).ToList()
        };
    }

    /// <summary>
    /// The key's predicate. A CVE is an exact token of the comma-separated list (spaces and a trailing comma tolerated), so
    /// CVE-2024-1234 never matches CVE-2024-12345 the way the list filter's <c>cve@=</c> does.
    /// </summary>
    private static Expression<Func<Vulnerability, bool>> Matching(string kind, string value)
    {
        switch (kind)
        {
            case AffectedHostsRules.Cve:
                var token = "," + value + ",";
                return v => v.Cves != null && ("," + v.Cves.Replace(" ", "").ToUpper() + ",").Contains(token);
            case AffectedHostsRules.Plugin:
                return v => v.RuleId == value;
            default:
                return v => v.Title == value;
        }
    }

    private static (string Field, bool Descending) ParseSort(string? sort)
    {
        var text = string.IsNullOrWhiteSpace(sort) ? AffectedHostsRules.DefaultSort : sort.Trim();
        var descending = text.StartsWith('-');
        var name = descending ? text[1..] : text;
        var field = AffectedHostsRules.SortFields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidParameterException("sort",
                        $"Sort by one of {string.Join(", ", AffectedHostsRules.SortFields)}, '-' first for descending.");
        return (field, descending);
    }

    /// <summary>The asked order, then the host name and the host id, so a page boundary is stable.</summary>
    private static IQueryable<HostRow> Sorted(IQueryable<HostRow> hosts, string field, bool descending)
    {
        IOrderedQueryable<HostRow> ordered = field switch
        {
            AffectedHostsRules.SortHostName => descending ? hosts.OrderByDescending(h => h.HostName) : hosts.OrderBy(h => h.HostName),
            AffectedHostsRules.SortFindings => descending ? hosts.OrderByDescending(h => h.Findings) : hosts.OrderBy(h => h.Findings),
            AffectedHostsRules.SortLifecycle => descending ? hosts.OrderByDescending(h => h.Lifecycle) : hosts.OrderBy(h => h.Lifecycle),
            AffectedHostsRules.SortFirstDetection => descending
                ? hosts.OrderByDescending(h => h.FirstDetection) : hosts.OrderBy(h => h.FirstDetection),
            AffectedHostsRules.SortLastDetection => descending
                ? hosts.OrderByDescending(h => h.LastDetection) : hosts.OrderBy(h => h.LastDetection),
            _ => descending ? hosts.OrderByDescending(h => h.SeverityRank) : hosts.OrderBy(h => h.SeverityRank)
        };

        return field == AffectedHostsRules.SortHostName
            ? ordered.ThenBy(h => h.HostId)
            : ordered.ThenBy(h => h.HostName).ThenBy(h => h.HostId);
    }

    private sealed class MatchRow
    {
        public int HostId { get; init; }
        public string? HostName { get; init; }
        public string? Ip { get; init; }
        public string? Severity { get; init; }
        public FindingStatus Lifecycle { get; init; }
        public DateTime FirstDetection { get; init; }
        public DateTime LastDetection { get; init; }
        public string? Analyst { get; init; }
    }

    private sealed class HostRow
    {
        public int HostId { get; init; }
        public string? HostName { get; init; }
        public string? Ip { get; init; }
        public int Findings { get; init; }
        public int OpenFindings { get; init; }
        public int SeverityRank { get; init; }
        public int Lifecycle { get; init; }
        public DateTime FirstDetection { get; init; }
        public DateTime LastDetection { get; init; }
    }
}
