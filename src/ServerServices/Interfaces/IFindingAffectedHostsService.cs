using Model.Findings;

namespace ServerServices.Interfaces;

/// <summary>
/// The hosts showing one vulnerability (M82, T530, S70): the findings matching a plugin or rule id, a CVE id or an exact
/// title, grouped by host. Findings and hosts are both read through the caller's entity scope, so a host the caller cannot
/// see is neither listed nor counted, even when a finding the caller can see points at it.
/// </summary>
public interface IFindingAffectedHostsService
{
    /// <summary>One page of the hosts and the totals over every page; a vulnerability nobody in scope has is an empty page.</summary>
    /// <exception cref="Model.Exceptions.InvalidParameterException">
    /// A kind, value, source, sort, page or page size outside <see cref="AffectedHostsRules"/>.
    /// </exception>
    Task<AffectedHostsPage> GetAffectedHostsAsync(AffectedHostsQuery query, CancellationToken ct = default);
}
