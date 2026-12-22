using System;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>The filters of <c>GET /Systemic/v1/Hosts</c> (S77 D6 row 7), named parameters only.</summary>
public sealed record SystemicHostQuery(
    string? Q = null, string? Ip = null, string? Fqdn = null, int? EntityId = null, bool IncludeDescendants = false,
    short? Status = null, string? Source = null, DateTime? VerifiedSince = null, string? Sort = null, int? Page = null,
    int? PageSize = null);

/// <summary>
/// T589 (S77 D6 rows 7-11): hosts for other systems, read through the DAL's host scope filter and projected without the
/// host's free-form <c>properties</c>. <paramref name="includeFindings"/> says whether the caller may read finding counts
/// (the controller decides: a token needs <c>vulnerabilities:read</c> as well). Refusals are <see cref="SystemicRequestException"/>.
/// </summary>
public interface ISystemicHostsService
{
    /// <summary>The <c>source</c> every host created through the systemic API carries.</summary>
    public const string Source = "systemic-api";

    Task<SystemicPage<SystemicHostSummary>> ListAsync(SystemicHostQuery query);

    Task<SystemicHostDetail> GetAsync(int id, bool includeFindings);

    Task<SystemicHostDetail> CreateAsync(JsonElement body, bool includeFindings);

    Task<SystemicHostDetail> UpdateAsync(int id, string? ifMatch, JsonElement body, bool includeFindings);

    /// <summary>Adds a service; answers it with the host's new tag, since the services are part of what the tag covers.</summary>
    Task<(SystemicHostService Service, string HostEtag)> AddServiceAsync(int id, string? ifMatch, JsonElement body);
}
